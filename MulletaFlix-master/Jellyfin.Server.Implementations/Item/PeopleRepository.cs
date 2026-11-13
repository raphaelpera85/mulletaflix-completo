using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AsyncKeyedLock;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MulletaFlix.Data.Enums;
using MulletaFlix.Database.Implementations;
using MulletaFlix.Database.Implementations.Entities;
using MulletaFlix.Extensions;
using MySqlConnector;

namespace MulletaFlix.Server.Implementations.Item;
#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

/// <summary>
/// Manager for handling people.
/// </summary>
/// <param name="dbProvider">Efcore Factory.</param>
/// <param name="itemTypeLookup">Items lookup service.</param>
/// <param name="logger">Repository logger.</param>
/// <remarks>
/// Initializes a new instance of the <see cref="PeopleRepository"/> class.
/// </remarks>
public class PeopleRepository(
    IDbContextFactory<MulletaFlixDbContext> dbProvider,
    IItemTypeLookup itemTypeLookup,
    ILogger<PeopleRepository>? logger = null) : IPeopleRepository
{
    private const int MaxUpdateAttempts = 3;
    private readonly IDbContextFactory<MulletaFlixDbContext> _dbProvider = dbProvider;
    private readonly ILogger<PeopleRepository> _logger = logger ?? NullLogger<PeopleRepository>.Instance;
    private static readonly AsyncKeyedLocker<Guid> _updateLock = new();
    private static readonly AsyncKeyedLocker<string> _missingPersonLock = new(o =>
    {
        o.PoolSize = 20;
        o.PoolInitialFill = 1;
    });

    private sealed class MissingPersonLockLease : IDisposable
    {
        private readonly List<IDisposable> _locks = new();

        public MissingPersonLockLease(IEnumerable<string> keys)
        {
            try
            {
                foreach (var key in keys)
                {
                    _locks.Add(_missingPersonLock.Lock(key));
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            for (var index = _locks.Count - 1; index >= 0; index--)
            {
                _locks[index].Dispose();
            }
        }
    }

    /// <inheritdoc/>
    public QueryResult<PersonInfo> GetPeople(InternalPeopleQuery filter)
    {
        using var context = _dbProvider.CreateDbContext();
        var dbQuery = TranslateQuery(context.Peoples.AsNoTracking(), context, filter);

        // Include PeopleBaseItemMap
        if (!filter.ItemId.IsEmpty())
        {
            dbQuery = dbQuery.Include(p => p.BaseItems!.Where(m => m.ItemId == filter.ItemId))
                .OrderBy(e => e.BaseItems!.First(e => e.ItemId == filter.ItemId).ListOrder)
                .ThenBy(e => e.PersonType)
                .ThenBy(e => e.Name);
        }
        else
        {
            // The Peoples table has one row per (Name, PersonType), so the same person can
            // appear multiple times (e.g. as Actor and GuestStar). Collapse to one row per
            // name so /Persons doesn't return the same BaseItem id repeatedly. Lowercase the
            // grouping key so case-only duplicates collapse together.
            var representativeIds = dbQuery
                .GroupBy(e => e.Name.ToLower())
                .Select(g => g.Min(e => e.Id));
            dbQuery = context.Peoples.AsNoTracking()
                .Where(p => representativeIds.Contains(p.Id))
                .OrderBy(e => e.Name);
        }

        var count = dbQuery.Count();
        if (filter.StartIndex.HasValue && filter.StartIndex > 0)
        {
            dbQuery = dbQuery.Skip(filter.StartIndex.Value);
        }

        if (filter.Limit > 0)
        {
            dbQuery = dbQuery.Take(filter.Limit);
        }

        return new QueryResult<PersonInfo>
        {
            StartIndex = filter.StartIndex ?? 0,
            TotalRecordCount = count,
            Items = dbQuery.AsEnumerable().Select(Map).ToArray(),
        };
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetPeopleNames(InternalPeopleQuery filter)
    {
        using var context = _dbProvider.CreateDbContext();
        var dbQuery = TranslateQuery(context.Peoples.AsNoTracking(), context, filter).Select(e => e.Name).Distinct();

        if (filter.StartIndex.HasValue && filter.StartIndex > 0)
        {
            dbQuery = dbQuery.Skip(filter.StartIndex.Value);
        }

        if (filter.Limit > 0)
        {
            dbQuery = dbQuery.OrderBy(e => e).Take(filter.Limit);
        }

        return dbQuery.ToArray();
    }

    /// <inheritdoc />
    public void UpdatePeople(Guid itemId, IReadOnlyList<PersonInfo> people)
    {
        using var updateLock = _updateLock.Lock(itemId);

        foreach (var person in people)
        {
            person.Name = person.Name.Trim();
            person.Role = person.Role?.Trim() ?? string.Empty;
        }

        // multiple metadata providers can provide the _same_ person; dedupe case-insensitively.
        people = people.DistinctBy(e => e.Name.ToLowerInvariant() + "-" + e.Type).ToArray();
        var personKeys = people.Select(e => e.Name.ToLowerInvariant() + "-" + e.Type).ToArray();
        var candidateNames = people.Select(e => e.Name).ToArray();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                UpdatePeople(itemId, people, personKeys, candidateNames);
                return;
            }
            catch (Exception exception) when (attempt < MaxUpdateAttempts && IsTransientLockFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Transient MariaDB lock failure while saving people for item {ItemId}; retrying attempt {Attempt}",
                    itemId,
                    attempt + 1);
                Thread.Sleep(TimeSpan.FromMilliseconds(attempt * 150));
            }
        }
    }

    private void UpdatePeople(Guid itemId, IReadOnlyList<PersonInfo> people, string[] personKeys, string[] candidateNames)
    {
        using var context = _dbProvider.CreateDbContext();

        // Filter on the indexed Name column first. The previous form projected a key computed in memory
        // (lowercased name + "-" + person type) and matched it with Enumerable.Contains, which EF cannot
        // translate once the compared value is computed rather than a plain column, so every call
        // materialised the whole Peoples table and filtered it client side. Measured on the production
        // host during a library scan: one full scan of the ~52.6k row table per second, about 3.16M rows
        // read per minute, because this runs for every item whose metadata is refreshed.
        // Name is utf8mb4_general_ci, so the server side IN is case-insensitive and returns a superset of
        // what the old predicate matched; the key comparison below still decides which rows are kept.
        //
        // Enumerable.Contains is spelled out on purpose. Written as `candidateNames.Contains(e.Name)` the
        // compiler binds to MemoryExtensions.Contains(ReadOnlySpan<string>, string), which EF cannot turn
        // into a query parameter: it fails while evaluating the parameter expression with
        // "GenericArguments[1], 'System.ReadOnlySpan`1[System.String]' ... violates the constraint of type
        // parameter 'TRet'", and every UpdatePeople call threw. All the other 20 call sites in this
        // assembly already qualify the call for the same reason.
        var existingPersons = context.Peoples
            .Where(e => Enumerable.Contains(candidateNames, e.Name))
            .AsNoTracking()
            .AsEnumerable()
            .Where(e => personKeys.Contains(e.Name.ToLower() + "-" + e.PersonType, StringComparer.Ordinal))
            .ToArray();

        // Different items may be refreshed at once. Lock only missing identities, then re-read them
        // after acquiring the locks so concurrent updates reuse the same row.
        var missingPersonKeys = people
            .Where(e => !existingPersons.Any(f => string.Equals(f.Name, e.Name, StringComparison.OrdinalIgnoreCase) && f.PersonType == e.Type.ToString()))
            .Select(e => e.Name.ToLowerInvariant() + "-" + e.Type)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToArray();
        using var personLocks = new MissingPersonLockLease(missingPersonKeys);

        using var transaction = context.Database.BeginTransaction();
        if (missingPersonKeys.Length > 0)
        {
            existingPersons = context.Peoples
                .Where(e => Enumerable.Contains(candidateNames, e.Name))
                .AsEnumerable()
                .Where(e => personKeys.Contains(e.Name.ToLower() + "-" + e.PersonType, StringComparer.Ordinal))
                .ToArray();
        }

        var toAdd = people
            .Where(e => !existingPersons.Any(f => string.Equals(f.Name, e.Name, StringComparison.OrdinalIgnoreCase) && f.PersonType == e.Type.ToString()))
            .Select(Map);
        context.Peoples.AddRange(toAdd);
        // The DbContext, transaction, and this entire method are synchronous; call the genuine
        // synchronous SaveChanges API instead of blocking on the async one (sync-over-async / Achado B-7).
        context.SaveChanges();

        var personsEntities = toAdd.Concat(existingPersons).ToArray();

        var existingMaps = context.PeopleBaseItemMap.Where(e => e.ItemId == itemId).ToList();
        var mapsToReplace = new List<PeopleBaseItemMap>();

        var listOrder = 0;

        foreach (var person in people)
        {
            var entityPerson = personsEntities.First(e => string.Equals(e.Name, person.Name, StringComparison.OrdinalIgnoreCase) && e.PersonType == person.Type.ToString());
            // Role is part of the database key, but MariaDB may compare it using a case-insensitive collation.
            // Match the existing relation by PeopleId so a casing-only role update changes the row instead of inserting a duplicate key.
            var existingMap = existingMaps.FirstOrDefault(e => e.PeopleId == entityPerson.Id);
            if (existingMap is null)
            {
                context.PeopleBaseItemMap.Add(new PeopleBaseItemMap()
                {
                    Item = null!,
                    ItemId = itemId,
                    People = null!,
                    PeopleId = entityPerson.Id,
                    ListOrder = listOrder,
                    SortOrder = person.SortOrder,
                    Role = person.Role
                });
            }
            else
            {
                if (!string.Equals(existingMap.Role, person.Role, StringComparison.Ordinal))
                {
                    context.PeopleBaseItemMap.Remove(existingMap);
                    mapsToReplace.Add(new PeopleBaseItemMap
                    {
                        Item = null!,
                        ItemId = itemId,
                        People = null!,
                        PeopleId = entityPerson.Id,
                        ListOrder = listOrder,
                        SortOrder = person.SortOrder,
                        Role = person.Role
                    });
                }
                else
                {
                    existingMap.ListOrder = listOrder;
                    existingMap.SortOrder = person.SortOrder;
                }

                existingMaps.Remove(existingMap);
            }

            listOrder++;
        }

        context.PeopleBaseItemMap.RemoveRange(existingMaps);

        // See the AddRange call above: this method and its DbContext are entirely synchronous.
        context.SaveChanges();
        if (mapsToReplace.Count > 0)
        {
            context.PeopleBaseItemMap.AddRange(mapsToReplace);
            context.SaveChanges();
        }

        transaction.Commit();
    }

    private static bool IsTransientLockFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is MySqlException mySqlException && mySqlException.Number is 1205 or 1213)
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> GetPeopleNamesByItems(IReadOnlyList<Guid> itemIds, IReadOnlyList<string> personTypes)
    {
        using var context = _dbProvider.CreateDbContext();
        var query = context.PeopleBaseItemMap
            .AsNoTracking()
            .Where(m => itemIds.Contains(m.ItemId));

        if (personTypes.Count > 0)
        {
            query = query.Where(m => personTypes.Contains(m.People.PersonType));
        }

        var rows = query
            .OrderBy(m => m.ListOrder)
            .Select(m => new { m.ItemId, m.People.Name })
            .ToList();

        var result = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var group in rows.GroupBy(r => r.ItemId))
        {
            var names = group
                .Select(r => r.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .Distinct()
                .ToArray();

            if (names.Length > 0)
            {
                result[group.Key] = names;
            }
        }

        return result;
    }

    private PersonInfo Map(People people)
    {
        var mapping = people.BaseItems?.FirstOrDefault();
        var personInfo = new PersonInfo()
        {
            Id = people.Id,
            Name = people.Name,
            Role = mapping?.Role,
            SortOrder = mapping?.SortOrder
        };
        if (Enum.TryParse<PersonKind>(people.PersonType, out var kind))
        {
            personInfo.Type = kind;
        }

        return personInfo;
    }

    private People Map(PersonInfo people)
    {
        var personInfo = new People()
        {
            Name = people.Name,
            PersonType = people.Type.ToString(),
            Id = people.Id,
        };

        return personInfo;
    }

    private IQueryable<People> TranslateQuery(IQueryable<People> query, MulletaFlixDbContext context, InternalPeopleQuery filter)
    {
        if (filter.User is not null && filter.IsFavorite.HasValue)
        {
            var personType = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Person];
            var oldQuery = query;

            query = context.UserData
                .Where(u => u.Item!.Type == personType && u.IsFavorite == filter.IsFavorite && u.UserId.Equals(filter.User.Id))
                .Join(oldQuery, e => e.Item!.Name, e => e.Name, (item, person) => person)
                .Distinct()
                .AsNoTracking();
        }

        if (!filter.ItemId.IsEmpty())
        {
            query = query.Where(e => e.BaseItems!.Any(w => w.ItemId.Equals(filter.ItemId)));
        }

        if (filter.ParentId != null)
        {
            query = query.Where(e => e.BaseItems!.Any(w => context.AncestorIds.Any(i => i.ParentItemId == filter.ParentId && i.ItemId == w.ItemId)));
        }

        if (!filter.AppearsInItemId.IsEmpty())
        {
            query = query.Where(e => e.BaseItems!.Any(w => w.ItemId.Equals(filter.AppearsInItemId)));
        }

        var queryPersonTypes = filter.PersonTypes.Where(IsValidPersonType).ToList();
        if (queryPersonTypes.Count > 0)
        {
            query = query.Where(e => queryPersonTypes.Contains(e.PersonType));
        }

        var queryExcludePersonTypes = filter.ExcludePersonTypes.Where(IsValidPersonType).ToList();

        if (queryExcludePersonTypes.Count > 0)
        {
            query = query.Where(e => !queryExcludePersonTypes.Contains(e.PersonType));
        }

        if (filter.MaxListOrder.HasValue && !filter.ItemId.IsEmpty())
        {
            query = query.Where(e => e.BaseItems!.Any(w => w.ItemId == filter.ItemId && w.ListOrder <= filter.MaxListOrder.Value));
        }

        if (!string.IsNullOrWhiteSpace(filter.NameContains))
        {
            var nameContainsUpper = filter.NameContains.ToUpper();
            query = query.Where(e => e.Name.ToUpper().Contains(nameContainsUpper));
        }

        if (!string.IsNullOrWhiteSpace(filter.NameStartsWith))
        {
            query = query.Where(e => e.Name.StartsWith(filter.NameStartsWith.ToLowerInvariant()));
        }

        if (!string.IsNullOrWhiteSpace(filter.NameLessThan))
        {
            query = query.Where(e => e.Name.CompareTo(filter.NameLessThan.ToLowerInvariant()) < 0);
        }

        if (!string.IsNullOrWhiteSpace(filter.NameStartsWithOrGreater))
        {
            query = query.Where(e => e.Name.CompareTo(filter.NameStartsWithOrGreater.ToLowerInvariant()) >= 0);
        }

        return query;
    }

    private bool IsAlphaNumeric(string str)
    {
        if (string.IsNullOrWhiteSpace(str))
        {
            return false;
        }

        for (int i = 0; i < str.Length; i++)
        {
            if (!char.IsLetter(str[i]) && !char.IsNumber(str[i]))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidPersonType(string value)
    {
        return IsAlphaNumeric(value);
    }
}

