using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.SystemBackupService;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MulletaFlix.Server.Extensions;
using MulletaFlix.Server.Helpers;
using MulletaFlix.Server.Implementations.FullSystemBackup;
using MulletaFlix.Server.Migrations;
using MulletaFlix.Server.Migrations.Stages;
using MulletaFlix.Server.ServerSetupApp;
using MulletaFlix.Testing;
using MySqlConnector;
using Serilog;
using Serilog.Core;

namespace MulletaFlix.Server.Integration.Tests
{
    /// <summary>
    /// Factory for bootstrapping the MulletaFlix application in memory for functional end to end tests.
    /// </summary>
    public class MulletaFlixApplicationFactory : WebApplicationFactory<Startup>
    {
        private static readonly string _testPathRoot = Path.Combine(Path.GetTempPath(), "MulletaFlix-test-data");
        private readonly ConcurrentBag<IDisposable> _disposableComponents = new ConcurrentBag<IDisposable>();
        private readonly string _testDatabaseName = "mulletaflix_test_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];
        private readonly string _testPluginDatabaseName = "mfx_intro_test_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];
        private readonly string _testDatabaseUserName = "mfx_test_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        private readonly string _testDatabasePassword = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        private string? _webHostPathRoot;
        private string? _originalMariaDbServer;
        private string? _originalMariaDbPort;
        private string? _originalPrefixedMariaDbPort;
        private string? _originalDatabaseName;
        private string? _originalPluginDatabaseName;
        private string? _originalMariaDbUser;
        private string? _originalMariaDbPassword;
        private string? _privateTestRoot;
        private bool _mariaDbPortEnvironmentOverridden;

        /// <summary>
        /// Initializes static members of the <see cref="MulletaFlixApplicationFactory"/> class.
        /// </summary>
        static MulletaFlixApplicationFactory()
        {
            // Perform static initialization that only needs to happen once per test-run
            Log.Logger = new LoggerConfiguration()
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
                .CreateLogger();
            StartupHelpers.PerformStaticInitialization();
        }

        internal string TestPluginDatabaseName => _testPluginDatabaseName;

        internal Action<ServerApplicationPaths>? BeforeBackupRecovery { get; set; }

        internal Action<ServerApplicationPaths>? BeforeStartupMigration { get; set; }

        internal async Task<bool> TestPluginDatabaseExistsAsync()
        {
            await using var connection = new MySqlConnection(MariaDbTestEnvironment.GetAdminConnection().ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = @databaseName;";
            command.Parameters.AddWithValue("@databaseName", TestPluginDatabaseName);
            return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 1;
        }

        /// <inheritdoc/>
        protected override IHostBuilder CreateHostBuilder()
        {
            // CreateHostBuilder is reached from a test when its client/server is first requested.
            // Skipping here keeps fixture construction side-effect free without a test database.
            MariaDbTestEnvironment.SkipUnlessConfigured();
            _ = MariaDbTestEnvironment.GetAdminConnection();
            return new HostBuilder();
        }

        private static MySqlConnectionStringBuilder CreateTestDatabaseConnection(
            string databaseName,
            string pluginDatabaseName,
            string userName,
            string password,
            MySqlConnectionStringBuilder adminConnection)
        {
            try
            {
                using var connection = new MySqlConnection(adminConnection.ConnectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
                command.ExecuteNonQuery();
                command.CommandText = $"CREATE DATABASE `{pluginDatabaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
                command.ExecuteNonQuery();
                command.CommandText = $"CREATE USER '{userName}'@'127.0.0.1' IDENTIFIED BY '{password}';";
                command.ExecuteNonQuery();
                command.CommandText = $"GRANT ALL PRIVILEGES ON `{databaseName}`.* TO '{userName}'@'127.0.0.1';";
                command.ExecuteNonQuery();
                command.CommandText = $"GRANT ALL PRIVILEGES ON `{pluginDatabaseName}`.* TO '{userName}'@'127.0.0.1';";
                command.ExecuteNonQuery();
            }
            catch (Exception creationFailure)
            {
                try
                {
                    DropTestDatabases(databaseName, pluginDatabaseName, userName);
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("Creating isolated MariaDB test resources failed, and cleanup also failed.", creationFailure, cleanupFailure);
                }

                throw;
            }

            var applicationConnection = new MySqlConnectionStringBuilder(adminConnection.ConnectionString)
            {
                Database = databaseName,
                UserID = userName,
                Password = password,
            };

            try
            {
                using var application = new MySqlConnection(applicationConnection.ConnectionString);
                application.Open();
                using var permissionCheck = application.CreateCommand();
                var forbiddenDatabase = "mfx_forbidden_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
                permissionCheck.CommandText = $"CREATE DATABASE `{forbiddenDatabase}`;";
                try
                {
                    permissionCheck.ExecuteNonQuery();
                }
                catch (MySqlException exception) when (exception.Number == 1044)
                {
                    return applicationConnection;
                }

                using (var admin = new MySqlConnection(adminConnection.ConnectionString))
                {
                    admin.Open();
                    using var cleanup = admin.CreateCommand();
                    cleanup.CommandText = $"DROP DATABASE IF EXISTS `{forbiddenDatabase}`;";
                    cleanup.ExecuteNonQuery();
                }

                throw new InvalidOperationException("The integration-test account can create a database outside its assigned schema.");
            }
            catch (Exception permissionCheckFailure)
            {
                try
                {
                    DropTestDatabases(databaseName, pluginDatabaseName, userName);
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("Validating isolated MariaDB permissions failed, and cleanup also failed.", permissionCheckFailure, cleanupFailure);
                }

                throw;
            }
        }

        /// <inheritdoc/>
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            // Skip ffmpeg check for testing
            Environment.SetEnvironmentVariable("MulletaFlix_FFMPEG__NOVALIDATION", "true");
            Environment.SetEnvironmentVariable("MulletaFlix_DISABLE_RUNTIME_METRICS", "true");
            _originalDisableExternalBootstrap = Environment.GetEnvironmentVariable("MFLX_DISABLE_EXTERNAL_BOOTSTRAP");
            Environment.SetEnvironmentVariable("MFLX_DISABLE_EXTERNAL_BOOTSTRAP", "true");
            var adminConnection = MariaDbTestEnvironment.GetAdminConnection();
            _originalMariaDbServer = Environment.GetEnvironmentVariable("MULLETAFLIX_DB_SERVER");
            _originalMariaDbPort = Environment.GetEnvironmentVariable("MULLETAFLIX_DB_PORT");
            _originalPrefixedMariaDbPort = Environment.GetEnvironmentVariable("MulletaFlix_DB_PORT");
            _originalDatabaseName = Environment.GetEnvironmentVariable("MulletaFlix_DATABASE_NAME");
            _originalPluginDatabaseName = Environment.GetEnvironmentVariable("MULLETAFLIX_TEST_INTROSKIPPER_DATABASE");
            _originalMariaDbUser = Environment.GetEnvironmentVariable("MULLETAFLIX_DB_USER");
            _originalMariaDbPassword = Environment.GetEnvironmentVariable("MULLETAFLIX_DB_PASSWORD");
            var testPort = adminConnection.Port.ToString(CultureInfo.InvariantCulture);
            Environment.SetEnvironmentVariable("MULLETAFLIX_DB_SERVER", adminConnection.Server);
            Environment.SetEnvironmentVariable("MULLETAFLIX_DB_PORT", testPort);
            Environment.SetEnvironmentVariable("MulletaFlix_DB_PORT", testPort);
            _mariaDbPortEnvironmentOverridden = true;
            // Isolate tests from any production MulletaFlix database: tests run
            // against their own database that is dropped/recreated per run.
            Environment.SetEnvironmentVariable("MulletaFlix_DATABASE_NAME", _testDatabaseName);
            Environment.SetEnvironmentVariable("MULLETAFLIX_TEST_INTROSKIPPER_DATABASE", TestPluginDatabaseName);
            var applicationConnection = CreateTestDatabaseConnection(
                _testDatabaseName,
                TestPluginDatabaseName,
                _testDatabaseUserName,
                _testDatabasePassword,
                adminConnection);
            Environment.SetEnvironmentVariable("MULLETAFLIX_DB_USER", applicationConnection.UserID);
            Environment.SetEnvironmentVariable("MULLETAFLIX_DB_PASSWORD", applicationConnection.Password);
            // Specify the startup command line options
            var commandLineOpts = new StartupOptions();

            // Use a temporary directory for the application paths
            var testPathRoot = BeforeBackupRecovery is null ? _testPathRoot : CreatePrivateTestRoot();
            var webHostPathRoot = Path.Combine(testPathRoot, "test-host-" + Path.GetFileNameWithoutExtension(Path.GetRandomFileName()));
            _webHostPathRoot = webHostPathRoot;
            Directory.CreateDirectory(Path.Combine(webHostPathRoot, "logs"));
            Directory.CreateDirectory(Path.Combine(webHostPathRoot, "config"));
            Directory.CreateDirectory(Path.Combine(webHostPathRoot, "cache"));
            Directory.CreateDirectory(Path.Combine(webHostPathRoot, "MulletaFlix-web"));
            var pluginConfigurationPath = Path.Combine(webHostPathRoot, "plugins", "configurations");
            Directory.CreateDirectory(pluginConfigurationPath);
            File.WriteAllText(
                Path.Combine(pluginConfigurationPath, "IntroSkipper.xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
                + "<PluginConfiguration xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n"
                + "  <AutoDetectIntros>false</AutoDetectIntros>\n"
                + "</PluginConfiguration>\n");

            // Pre-initialize the system configuration expected by the legacy
            // network migration. A fresh test host otherwise reaches
            // CreateNetworkConfiguration with a path that does not exist,
            // producing a flaky DirectoryNotFoundException during startup.
            File.WriteAllText(
                Path.Combine(webHostPathRoot, "config", "system.xml"),
                "<ServerConfiguration />");

            var appPaths = new ServerApplicationPaths(
                webHostPathRoot,
                Path.Combine(webHostPathRoot, "logs"),
                Path.Combine(webHostPathRoot, "config"),
                Path.Combine(webHostPathRoot, "cache"),
                Path.Combine(webHostPathRoot, "MulletaFlix-web"));

            // Create the logging config file
            // TODO: We shouldn't need to do this since we are only logging to console
            StartupHelpers.InitLoggingConfigFile(appPaths).GetAwaiter().GetResult();

            // Create a copy of the application configuration to use for startup
            var startupConfig = Program.CreateAppConfiguration(commandLineOpts, appPaths);

            // The host owns the logger factory registered during service setup.
            // Reusing a disposable SerilogLoggerFactory here allowed the test host
            // to dispose it before migrations completed, causing startup failures.
            ILoggerFactory loggerFactory = NullLoggerFactory.Instance;

            // Create the app host and initialize it
            var appHost = new TestAppHost(
                appPaths,
                loggerFactory,
                commandLineOpts,
                startupConfig);
            _disposableComponents.Add(appHost);

            builder.ConfigureServices(services => appHost.Init(services))
                .ConfigureWebHostBuilder(appHost, startupConfig, appPaths, NullLogger.Instance)
                .ConfigureAppConfiguration((context, builder) =>
                {
                    builder
                        .SetBasePath(appPaths.ConfigurationDirectoryPath)
                        .AddInMemoryCollection(ConfigurationOptions.DefaultConfiguration)
                        .AddEnvironmentVariables("MulletaFlix_")
                        .AddInMemoryCollection(commandLineOpts.ConvertToConfig());
                })
                .ConfigureServices(e => e
                    .AddSingleton<IStartupLogger, NullStartupLogger<object>>()
                    .AddTransient(typeof(IStartupLogger<>), typeof(NullStartupLogger<>))
                    .AddSingleton(e)
                    .RemoveAll<ILoggerFactory>()
                    .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance));
        }

        /// <inheritdoc/>
        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = builder.Build();
            var appHost = (TestAppHost)host.Services.GetRequiredService<IApplicationHost>();
            appHost.ServiceProvider = host.Services;
            var applicationPaths = appHost.ServiceProvider.GetRequiredService<IApplicationPaths>();

            // Some startup services can recreate/normalize application paths while
            // the host is being built. Re-assert the migration precondition at the
            // exact point where startup migrations begin, so a fresh test host
            // cannot race with a missing configuration directory.
            Directory.CreateDirectory(applicationPaths.ConfigurationDirectoryPath);
            if (!File.Exists(applicationPaths.SystemConfigurationFilePath))
            {
                File.WriteAllText(applicationPaths.SystemConfigurationFilePath, "<ServerConfiguration />");
            }

            var serverApplicationPaths = (ServerApplicationPaths)applicationPaths;
            if (BeforeBackupRecovery is null)
            {
                Program.ApplyStartupMigrationAsync(serverApplicationPaths, appHost.ServiceProvider.GetRequiredService<IConfiguration>(), new()).GetAwaiter().GetResult();
                Program.ApplyCoreMigrationsAsync(appHost.ServiceProvider, Migrations.Stages.MulletaFlixMigrationStageTypes.CoreInitialisation).GetAwaiter().GetResult();
                appHost.InitializeServices(Mock.Of<IConfiguration>()).GetAwaiter().GetResult();
                Program.ApplyCoreMigrationsAsync(appHost.ServiceProvider, Migrations.Stages.MulletaFlixMigrationStageTypes.AppInitialisation).GetAwaiter().GetResult();
            }
            else
            {
                BeforeBackupRecovery.Invoke(serverApplicationPaths);
                var backupService = appHost.ServiceProvider.GetRequiredService<IBackupService>() as BackupService
                    ?? throw new InvalidOperationException("The integration host must use the production backup recovery service.");
                var initialized = Program.RunAfterBackupRecoveryAsync(
                    backupService,
                    recoveredPath => Program.ContinueAfterBackupRecoveryAsync(backupService, null, recoveredPath),
                    async () =>
                    {
                        BeforeStartupMigration?.Invoke(serverApplicationPaths);
                        _ = appHost.ConfigurationManager.GetTranscodePath();
                        await Program.ApplyStartupMigrationAsync(
                            serverApplicationPaths,
                            appHost.ServiceProvider.GetRequiredService<IConfiguration>(),
                            new()).ConfigureAwait(false);
                    },
                    async () =>
                    {
                        var migrationService = ActivatorUtilities.CreateInstance<MulletaFlixMigrationService>(appHost.ServiceProvider);
                        await migrationService.PrepareSystemForMigration(NullLogger.Instance).ConfigureAwait(false);
                        await migrationService.MigrateStepAsync(MulletaFlixMigrationStageTypes.CoreInitialisation, appHost.ServiceProvider).ConfigureAwait(false);
                        await appHost.InitializeServices(appHost.ServiceProvider.GetRequiredService<IConfiguration>()).ConfigureAwait(false);
                        await migrationService.MigrateStepAsync(MulletaFlixMigrationStageTypes.AppInitialisation, appHost.ServiceProvider).ConfigureAwait(false);
                        await migrationService.CleanupSystemAfterMigration(NullLogger.Instance).ConfigureAwait(false);
                    }).GetAwaiter().GetResult();
                if (!initialized)
                {
                    throw new InvalidOperationException("The integration host did not complete startup after backup recovery.");
                }
            }

            host.Start();

            appHost.RunStartupTasksAsync().GetAwaiter().GetResult();

            return host;
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            // WebApplicationFactory owns the host and must be disposed before its
            // application-path directory can be removed on Windows. It also owns
            // the application host registered in the service provider, so disposing
            // _disposableComponents here would dispose the same host twice.
            try
            {
                ExecuteCleanupActions(
                    "Failed to dispose the server integration-test host or clean its isolated MariaDB resources.",
                    new Action[]
                    {
                        () => base.Dispose(disposing),
                        () =>
                        {
                            if (MariaDbTestEnvironment.IsConfigured)
                            {
                                DropTestDatabases(_testDatabaseName, TestPluginDatabaseName, _testDatabaseUserName);
                            }
                        }
                    });
            }
            finally
            {
                if (_mariaDbPortEnvironmentOverridden)
                {
                    Environment.SetEnvironmentVariable("MULLETAFLIX_DB_SERVER", _originalMariaDbServer);
                    Environment.SetEnvironmentVariable("MULLETAFLIX_DB_PORT", _originalMariaDbPort);
                    Environment.SetEnvironmentVariable("MulletaFlix_DB_PORT", _originalPrefixedMariaDbPort);
                    Environment.SetEnvironmentVariable("MulletaFlix_DATABASE_NAME", _originalDatabaseName);
                    Environment.SetEnvironmentVariable("MULLETAFLIX_TEST_INTROSKIPPER_DATABASE", _originalPluginDatabaseName);
                    Environment.SetEnvironmentVariable("MULLETAFLIX_DB_USER", _originalMariaDbUser);
                    Environment.SetEnvironmentVariable("MULLETAFLIX_DB_PASSWORD", _originalMariaDbPassword);
                    _mariaDbPortEnvironmentOverridden = false;
                }
                _disposableComponents.Clear();

                if (_webHostPathRoot is not null)
                {
                    try
                    {
                        if (Directory.Exists(_webHostPathRoot))
                        {
                            Directory.Delete(_webHostPathRoot, recursive: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to clean integration test host directory '{_webHostPathRoot}': {ex.Message}");
                    }
                    finally
                    {
                        _webHostPathRoot = null;
                    }
                }

                if (_privateTestRoot is not null)
                {
                    try
                    {
                        if (Directory.Exists(_privateTestRoot))
                        {
                            Directory.Delete(_privateTestRoot, recursive: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to clean private integration test root '{_privateTestRoot}': {ex.Message}");
                    }
                    finally
                    {
                        _privateTestRoot = null;
                    }
                }
            }

            if (_privateTestRoot is not null)
            {
                try
                {
                    if (Directory.Exists(_privateTestRoot))
                    {
                        Directory.Delete(_privateTestRoot, recursive: true);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to clean private integration test root '{_privateTestRoot}': {ex.Message}");
                }
                finally
                {
                    _privateTestRoot = null;
                }
            }
        }

        private string CreatePrivateTestRoot()
        {
            _privateTestRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".mfx-startup-recovery-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(_privateTestRoot);
            if (OperatingSystem.IsWindows())
            {
                var user = System.Security.Principal.WindowsIdentity.GetCurrent().User
                    ?? throw new UnauthorizedAccessException("The integration restore fixture has no current user SID.");
                var security = new System.Security.AccessControl.DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.SetOwner(user);
                foreach (var sid in new[]
                {
                    user,
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null)
                })
                {
                    security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                        sid,
                        System.Security.AccessControl.FileSystemRights.FullControl,
                        System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                        System.Security.AccessControl.PropagationFlags.None,
                        System.Security.AccessControl.AccessControlType.Allow));
                }

                new DirectoryInfo(_privateTestRoot).SetAccessControl(security);
            }
            else if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(_privateTestRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            return _privateTestRoot;
        }

        private static void DropTestDatabases(string databaseName, string pluginDatabaseName, string userName)
        {
            using var connection = new MySqlConnection(MariaDbTestEnvironment.GetAdminConnection().ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            ExecuteCleanupStatements(
                databaseName,
                new[]
                {
                    $"DROP DATABASE IF EXISTS `{databaseName}`;",
                    $"DROP DATABASE IF EXISTS `{pluginDatabaseName}`;",
                    $"DROP USER IF EXISTS '{userName}'@'127.0.0.1';"
                },
                statement =>
                {
                    command.CommandText = statement;
                    command.ExecuteNonQuery();
                });
        }

        internal static void ExecuteCleanupStatements(string databaseName, IEnumerable<string> statements, Action<string> executeStatement)
        {
            var cleanupFailures = new List<Exception>();
            foreach (var statement in statements)
            {
                try
                {
                    executeStatement(statement);
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(exception);
                }
            }

            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException($"Failed to drop all resources for integration-test database '{databaseName}'.", cleanupFailures);
            }
        }

        internal static void ExecuteCleanupActions(string message, IEnumerable<Action> cleanupActions)
        {
            var cleanupFailures = new List<Exception>();
            foreach (var cleanupAction in cleanupActions)
            {
                try
                {
                    cleanupAction();
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(exception);
                }
            }

            if (cleanupFailures.Count == 1)
            {
                ExceptionDispatchInfo.Capture(cleanupFailures[0]).Throw();
            }

            if (cleanupFailures.Count > 1)
            {
                throw new AggregateException(message, cleanupFailures);
            }
        }

        private sealed class NullStartupLogger<TCategory> : IStartupLogger<TCategory>
        {
            public StartupLogTopic? Topic { get; } = new();

            public IStartupLogger BeginGroup(FormattableString logEntry)
            {
                return this;
            }

            public IStartupLogger<TCategory1> BeginGroup<TCategory1>(FormattableString logEntry)
            {
                return new NullStartupLogger<TCategory1>();
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return NullLogger.Instance.BeginScope(state);
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return NullLogger.Instance.IsEnabled(logLevel);
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                NullLogger.Instance.Log(logLevel, eventId, state, exception, formatter);
            }

            public Microsoft.Extensions.Logging.ILogger With(Microsoft.Extensions.Logging.ILogger logger)
            {
                return this;
            }

            public IStartupLogger<TCategory1> With<TCategory1>(Microsoft.Extensions.Logging.ILogger logger)
            {
                return new NullStartupLogger<TCategory1>();
            }

            IStartupLogger<TCategory> IStartupLogger<TCategory>.BeginGroup(FormattableString logEntry)
            {
                return new NullStartupLogger<TCategory>();
            }

            IStartupLogger IStartupLogger.With(Microsoft.Extensions.Logging.ILogger logger)
            {
                return this;
            }

            IStartupLogger<TCategory> IStartupLogger<TCategory>.With(Microsoft.Extensions.Logging.ILogger logger)
            {
                return this;
            }
        }
    }
}
