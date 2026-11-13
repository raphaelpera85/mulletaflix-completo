using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MulletaFlix.Api.Attributes;
using MulletaFlix.Api.Extensions;
using MulletaFlix.Api.Helpers;
using MulletaFlix.Data;
using MulletaFlix.Database.Implementations.Enums;
using MulletaFlix.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Branding;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Providers;
using MediaBrowser.Model.Users;
using User = MulletaFlix.Database.Implementations.Entities.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace MulletaFlix.Api.Controllers;

/// <summary>
/// Image controller.
/// </summary>
[Route("")]
public class ImageController : BaseMulletaFlixApiController
{
    private const int MaxSplashscreenUploadBytes = 20 * 1024 * 1024;
    private const int MaxSplashscreenEncodedBytes = 28 * 1024 * 1024;
    private const long MaxSplashscreenPixelCount = 16_777_216;
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IImageProcessor _imageProcessor;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<ImageController> _logger;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly IApplicationPaths _appPaths;
    private readonly INetworkManager _networkManager;
    private readonly IDeviceManager _deviceManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageController"/> class.
    /// </summary>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="providerManager">Instance of the <see cref="IProviderManager"/> interface.</param>
    /// <param name="imageProcessor">Instance of the <see cref="IImageProcessor"/> interface.</param>
    /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{ImageController}"/> interface.</param>
    /// <param name="serverConfigurationManager">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    /// <param name="appPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="networkManager">Instance of the <see cref="INetworkManager"/> interface.</param>
    /// <param name="deviceManager">Instance of the <see cref="IDeviceManager"/> interface.</param>
    public ImageController(
        IUserManager userManager,
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        IImageProcessor imageProcessor,
        IFileSystem fileSystem,
        ILogger<ImageController> logger,
        IServerConfigurationManager serverConfigurationManager,
        IApplicationPaths appPaths,
        INetworkManager networkManager,
        IDeviceManager deviceManager)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _imageProcessor = imageProcessor;
        _fileSystem = fileSystem;
        _logger = logger;
        _serverConfigurationManager = serverConfigurationManager;
        _appPaths = appPaths;
        _networkManager = networkManager;
        _deviceManager = deviceManager;
    }

    private static CryptoStream GetFromBase64Stream(Stream inputStream)
        => new CryptoStream(inputStream, new FromBase64Transform(), CryptoStreamMode.Read);

    /// <summary>
    /// Sets the user image.
    /// </summary>
    /// <param name="userId">User Id.</param>
    /// <response code="204">Image updated.</response>
    /// <response code="403">User does not have permission to delete the image.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpPost("UserImage")]
    [Authorize]
    [AcceptsImageFile]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> PostUserImage(
        [FromQuery] Guid? userId)
    {
        var requestUserId = RequestHelpers.GetUserId(User, userId);
        var user = _userManager.GetUserById(requestUserId);
        if (user is null)
        {
            return NotFound();
        }

        if (!RequestHelpers.AssertCanUpdateUser(HttpContext.User, user, true))
        {
            return StatusCode(StatusCodes.Status403Forbidden, "User is not allowed to update the image.");
        }

        if (!TryGetImageExtensionFromContentType(Request.ContentType, out string? extension))
        {
            return BadRequest("Incorrect ContentType.");
        }

        var stream = GetFromBase64Stream(Request.Body);
        await using (stream.ConfigureAwait(false))
        {
            using (await _userManager.AcquireProfileImageUpdateLockAsync(requestUserId).ConfigureAwait(false))
            {
                user = _userManager.GetUserById(requestUserId);
                if (user is null)
                {
                    return NotFound();
                }

                if (!RequestHelpers.AssertCanUpdateUser(HttpContext.User, user, true))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, "User is not allowed to update the image.");
                }

                // Handle image/png; charset=utf-8
                var mimeType = Request.ContentType?.Split(';').FirstOrDefault();
                if (!FileSystemHelper.TryGetChildPath(
                        _serverConfigurationManager.ApplicationPaths.UserConfigurationDirectoryPath,
                        user.Username,
                        out var userDataPath))
                {
                    return BadRequest("Invalid username path.");
                }

                Directory.CreateDirectory(userDataPath);
                var previousProfileImage = user.ProfileImage;
                var newProfileImagePath = Path.Combine(userDataPath, "profile-" + Guid.NewGuid().ToString("N") + extension);
                var profileClearAttempted = false;

                try
                {
                    // Save to a unique path before changing the persisted image reference. A failed
                    // write must not destroy the current image or overwrite a file another request uses.
                    await _providerManager
                        .SaveImage(stream, mimeType, newProfileImagePath)
                        .ConfigureAwait(false);

                    user = _userManager.GetUserById(requestUserId);
                    if (user is null)
                    {
                        TryDeleteProfileImageFile(newProfileImagePath, requestUserId);
                        return NotFound();
                    }

                    if (!RequestHelpers.AssertCanUpdateUser(HttpContext.User, user, true))
                    {
                        TryDeleteProfileImageFile(newProfileImagePath, requestUserId);
                        return StatusCode(StatusCodes.Status403Forbidden, "User is not allowed to update the image.");
                    }

                    previousProfileImage = user.ProfileImage;
                    if (previousProfileImage is not null)
                    {
                        profileClearAttempted = true;
                        await _userManager.ClearProfileImageAsync(user).ConfigureAwait(false);
                    }

                    user.ProfileImage = new Database.Implementations.Entities.ImageInfo(newProfileImagePath);
                    await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
                }
                catch
                {
                    User? persistedUser = null;
                    var persistedStateKnown = true;
                    try
                    {
                        persistedUser = _userManager.GetUserById(requestUserId);
                    }
                    catch (Exception inspectionException)
                    {
                        persistedStateKnown = false;
                        _logger.LogWarning(inspectionException, "Failed to inspect profile image after upload failure for user {UserId}", requestUserId);
                    }

                    var replacementWasCommitted = persistedUser?.ProfileImage is not null
                        && string.Equals(persistedUser.ProfileImage.Path, newProfileImagePath, StringComparison.Ordinal);

                    if (!replacementWasCommitted && profileClearAttempted && previousProfileImage is not null && persistedUser?.ProfileImage is null)
                    {
                        // ClearProfileImageAsync can commit before throwing. Recreate the relation
                        // with a fresh key if the previous relation is now absent.
                        persistedUser.ProfileImage = new Database.Implementations.Entities.ImageInfo(previousProfileImage.Path)
                        {
                            LastModified = previousProfileImage.LastModified
                        };
                        try
                        {
                            await _userManager.UpdateUserAsync(persistedUser).ConfigureAwait(false);
                        }
                        catch (Exception rollbackException)
                        {
                            _logger.LogWarning(rollbackException, "Failed to restore profile image metadata for user {UserId}", requestUserId);
                        }
                    }

                    if (!replacementWasCommitted)
                    {
                        if (persistedStateKnown)
                        {
                            TryDeleteProfileImageFile(newProfileImagePath, requestUserId);
                        }
                        else
                        {
                            _logger.LogWarning(
                                "Retaining staged profile image because persistence state is unknown for user {UserId}",
                                requestUserId);
                        }

                        throw;
                    }
                }

                if (previousProfileImage is not null
                    && !FileSystemHelper.PathsEqual(previousProfileImage.Path, newProfileImagePath)
                    && FileSystemHelper.IsPathWithinRoot(previousProfileImage.Path, userDataPath))
                {
                    TryDeleteProfileImageFile(previousProfileImage.Path, requestUserId);
                }

                return NoContent();
            }
        }
    }

    private void TryDeleteProfileImageFile(string path, Guid userId)
    {
        try
        {
            _fileSystem.DeleteFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Failed to remove stale profile image file for user {UserId}", userId);
        }
    }

    /// <summary>
    /// Sets the user image.
    /// </summary>
    /// <param name="userId">User Id.</param>
    /// <param name="imageType">(Unused) Image type.</param>
    /// <response code="204">Image updated.</response>
    /// <response code="403">User does not have permission to delete the image.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpPost("Users/{userId}/Images/{imageType}")]
    [Authorize]
    [Obsolete("Kept for backwards compatibility")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [AcceptsImageFile]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "imageType", Justification = "Imported from ServiceStack")]
    public Task<ActionResult> PostUserImageLegacy(
        [FromRoute, Required] Guid userId,
        [FromRoute, Required] ImageType imageType)
        => PostUserImage(userId);

    /// <summary>
    /// Sets the user image.
    /// </summary>
    /// <param name="userId">User Id.</param>
    /// <param name="imageType">(Unused) Image type.</param>
    /// <param name="index">(Unused) Image index.</param>
    /// <response code="204">Image updated.</response>
    /// <response code="403">User does not have permission to delete the image.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpPost("Users/{userId}/Images/{imageType}/{index}")]
    [Authorize]
    [Obsolete("Kept for backwards compatibility")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [AcceptsImageFile]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "imageType", Justification = "Imported from ServiceStack")]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "index", Justification = "Imported from ServiceStack")]
    public Task<ActionResult> PostUserImageByIndexLegacy(
        [FromRoute, Required] Guid userId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute] int index)
        => PostUserImage(userId);

    /// <summary>
    /// Delete the user's image.
    /// </summary>
    /// <param name="userId">User Id.</param>
    /// <response code="204">Image deleted.</response>
    /// <response code="403">User does not have permission to delete the image.</response>
    /// <response code="500">Image could not be deleted.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpDelete("UserImage")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult> DeleteUserImage(
        [FromQuery] Guid? userId)
    {
        var requestUserId = RequestHelpers.GetUserId(User, userId);
        var user = _userManager.GetUserById(requestUserId);
        if (user is null)
        {
            return NotFound();
        }

        if (!RequestHelpers.AssertCanUpdateUser(HttpContext.User, user, true))
        {
            return StatusCode(StatusCodes.Status403Forbidden, "User is not allowed to delete the image.");
        }

        using (await _userManager.AcquireProfileImageUpdateLockAsync(requestUserId).ConfigureAwait(false))
        {
            user = _userManager.GetUserById(requestUserId);
            if (user is null)
            {
                return NotFound();
            }

            if (!RequestHelpers.AssertCanUpdateUser(HttpContext.User, user, true))
            {
                return StatusCode(StatusCodes.Status403Forbidden, "User is not allowed to delete the image.");
            }

            if (user.ProfileImage is null)
            {
                return NoContent();
            }

            if (!FileSystemHelper.TryGetChildPath(
                    _serverConfigurationManager.ApplicationPaths.UserConfigurationDirectoryPath,
                    user.Username,
                    out var userDataPath))
            {
                return StatusCode(StatusCodes.Status500InternalServerError, "Image could not be deleted.");
            }

            if (!FileSystemHelper.IsPathWithinRoot(user.ProfileImage.Path, userDataPath))
            {
                _logger.LogWarning(
                    "Refusing to delete profile image outside the user's configuration directory for user {UserId}",
                    requestUserId);
                return StatusCode(StatusCodes.Status500InternalServerError, "Image could not be deleted.");
            }

            try
            {
                _fileSystem.DeleteFile(user.ProfileImage.Path);
            }
            catch (IOException e)
            {
                _logger.LogError(e, "Error deleting user profile image:");
                return StatusCode(StatusCodes.Status500InternalServerError, "Image could not be deleted.");
            }

            await _userManager.ClearProfileImageAsync(user).ConfigureAwait(false);
            return NoContent();
        }
    }

    /// <summary>
    /// Delete the user's image.
    /// </summary>
    /// <param name="userId">User Id.</param>
    /// <param name="imageType">(Unused) Image type.</param>
    /// <param name="index">(Unused) Image index.</param>
    /// <response code="204">Image deleted.</response>
    /// <response code="403">User does not have permission to delete the image.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpDelete("Users/{userId}/Images/{imageType}")]
    [Authorize]
    [Obsolete("Kept for backwards compatibility")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "imageType", Justification = "Imported from ServiceStack")]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "index", Justification = "Imported from ServiceStack")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<ActionResult> DeleteUserImageLegacy(
        [FromRoute, Required] Guid userId,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] int? index = null)
        => DeleteUserImage(userId);

    /// <summary>
    /// Delete the user's image.
    /// </summary>
    /// <param name="userId">User Id.</param>
    /// <param name="imageType">(Unused) Image type.</param>
    /// <param name="index">(Unused) Image index.</param>
    /// <response code="204">Image deleted.</response>
    /// <response code="403">User does not have permission to delete the image.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpDelete("Users/{userId}/Images/{imageType}/{index}")]
    [Authorize]
    [Obsolete("Kept for backwards compatibility")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "imageType", Justification = "Imported from ServiceStack")]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "index", Justification = "Imported from ServiceStack")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<ActionResult> DeleteUserImageByIndexLegacy(
        [FromRoute, Required] Guid userId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute] int index)
        => DeleteUserImage(userId);

    /// <summary>
    /// Delete an item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">The image index.</param>
    /// <response code="204">Image deleted.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if item not found.</returns>
    [HttpDelete("Items/{itemId}/Images/{imageType}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteItemImage(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        await item.DeleteImageAsync(imageType, imageIndex ?? 0).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Delete an item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">The image index.</param>
    /// <response code="204">Image deleted.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if item not found.</returns>
    [HttpDelete("Items/{itemId}/Images/{imageType}/{imageIndex}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteItemImageByIndex(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute] int imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        await item.DeleteImageAsync(imageType, imageIndex).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Set item image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <response code="204">Image saved.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if item not found.</returns>
    [HttpPost("Items/{itemId}/Images/{imageType}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [AcceptsImageFile]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "index", Justification = "Imported from ServiceStack")]
    public async Task<ActionResult> SetItemImage(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        if (!TryGetImageExtensionFromContentType(Request.ContentType, out _))
        {
            return BadRequest("Incorrect ContentType.");
        }

        var stream = GetFromBase64Stream(Request.Body);
        await using (stream.ConfigureAwait(false))
        {
            // Handle image/png; charset=utf-8
            var mimeType = Request.ContentType?.Split(';').FirstOrDefault();
            await _providerManager.SaveImage(item, stream, mimeType, imageType, null, HttpContext.RequestAborted).ConfigureAwait(false);
            await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, HttpContext.RequestAborted).ConfigureAwait(false);

            return NoContent();
        }
    }

    /// <summary>
    /// Set item image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="204">Image saved.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if item not found.</returns>
    [HttpPost("Items/{itemId}/Images/{imageType}/{imageIndex}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [AcceptsImageFile]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> SetItemImageByIndex(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute] int imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        if (!TryGetImageExtensionFromContentType(Request.ContentType, out _))
        {
            return BadRequest("Incorrect ContentType.");
        }

        var stream = GetFromBase64Stream(Request.Body);
        await using (stream.ConfigureAwait(false))
        {
            // Handle image/png; charset=utf-8
            var mimeType = Request.ContentType?.Split(';').FirstOrDefault();
            await _providerManager.SaveImage(item, stream, mimeType, imageType, imageIndex, HttpContext.RequestAborted).ConfigureAwait(false);
            await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, HttpContext.RequestAborted).ConfigureAwait(false);

            return NoContent();
        }
    }

    /// <summary>
    /// Updates the index for an item image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Old image index.</param>
    /// <param name="newIndex">New image index.</param>
    /// <response code="204">Image index updated.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if item not found.</returns>
    [HttpPost("Items/{itemId}/Images/{imageType}/{imageIndex}/Index")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UpdateItemImageIndex(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int imageIndex,
        [FromQuery, Required] int newIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        await item.SwapImagesAsync(imageType, imageIndex, newIndex).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Get item image infos.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <response code="200">Item images returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>The list of image infos on success, or <see cref="NotFoundResult"/> if item not found.</returns>
    [HttpGet("Items/{itemId}/Images")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IEnumerable<ImageInfo>>> GetItemImageInfos([FromRoute, Required] Guid itemId)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        var list = new List<ImageInfo>();
        var itemImages = item.ImageInfos;

        if (itemImages.Length == 0)
        {
            // short-circuit
            return list;
        }

        await _libraryManager.UpdateImagesAsync(item, cancellationToken: HttpContext.RequestAborted).ConfigureAwait(false); // this makes sure dimensions and hashes are correct

        foreach (var image in itemImages)
        {
            if (!item.AllowsMultipleImages(image.Type))
            {
                var info = GetImageInfo(item, image, null);

                if (info is not null)
                {
                    list.Add(info);
                }
            }
        }

        foreach (var imageType in itemImages.Select(i => i.Type).Distinct().Where(item.AllowsMultipleImages))
        {
            var index = 0;

            // Prevent implicitly captured closure
            var currentImageType = imageType;

            foreach (var image in itemImages.Where(i => i.Type == currentImageType))
            {
                var info = GetImageInfo(item, image, index);

                if (info is not null)
                {
                    list.Add(info);
                }

                index++;
            }
        }

        return list;
    }

    /// <summary>
    /// Gets the item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Optional. The <see cref="ImageFormat"/> of the returned image.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Items/{itemId}/Images/{imageType}")]
    [HttpHead("Items/{itemId}/Images/{imageType}", Name = "HeadItemImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetItemImage(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                itemId,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Optional. The <see cref="ImageFormat"/> of the returned image.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Items/{itemId}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Items/{itemId}/Images/{imageType}/{imageIndex}", Name = "HeadItemImageByIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetItemImageByIndex(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute] int imageIndex,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                itemId,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Items/{itemId}/Images/{imageType}/{imageIndex}/{tag}/{format}/{maxWidth}/{maxHeight}/{percentPlayed}/{unplayedCount}")]
    [HttpHead("Items/{itemId}/Images/{imageType}/{imageIndex}/{tag}/{format}/{maxWidth}/{maxHeight}/{percentPlayed}/{unplayedCount}", Name = "HeadItemImage2")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetItemImage2(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int maxWidth,
        [FromRoute, Required] int maxHeight,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromRoute, Required] string tag,
        [FromRoute, Required] ImageFormat format,
        [FromRoute, Required] double percentPlayed,
        [FromRoute, Required] int unplayedCount,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromRoute, Required] int imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                itemId,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get artist image by name.
    /// </summary>
    /// <param name="name">Artist name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Artists/{name}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Artists/{name}/Images/{imageType}/{imageIndex}", Name = "HeadArtistImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetArtistImage(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromRoute, Required] int imageIndex)
    {
        var item = _libraryManager.GetArtist(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get genre image by name.
    /// </summary>
    /// <param name="name">Genre name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Genres/{name}/Images/{imageType}")]
    [HttpHead("Genres/{name}/Images/{imageType}", Name = "HeadGenreImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetGenreImage(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetGenre(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get genre image by name.
    /// </summary>
    /// <param name="name">Genre name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Genres/{name}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Genres/{name}/Images/{imageType}/{imageIndex}", Name = "HeadGenreImageByIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetGenreImageByIndex(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int imageIndex,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
    {
        var item = _libraryManager.GetGenre(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get music genre image by name.
    /// </summary>
    /// <param name="name">Music genre name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("MusicGenres/{name}/Images/{imageType}")]
    [HttpHead("MusicGenres/{name}/Images/{imageType}", Name = "HeadMusicGenreImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetMusicGenreImage(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetMusicGenre(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get music genre image by name.
    /// </summary>
    /// <param name="name">Music genre name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("MusicGenres/{name}/Images/{imageType}/{imageIndex}")]
    [HttpHead("MusicGenres/{name}/Images/{imageType}/{imageIndex}", Name = "HeadMusicGenreImageByIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetMusicGenreImageByIndex(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int imageIndex,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
    {
        var item = _libraryManager.GetMusicGenre(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get person image by name.
    /// </summary>
    /// <param name="name">Person name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Persons/{name}/Images/{imageType}")]
    [HttpHead("Persons/{name}/Images/{imageType}", Name = "HeadPersonImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetPersonImage(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetPerson(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get person image by name.
    /// </summary>
    /// <param name="name">Person name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Persons/{name}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Persons/{name}/Images/{imageType}/{imageIndex}", Name = "HeadPersonImageByIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetPersonImageByIndex(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int imageIndex,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
    {
        var item = _libraryManager.GetPerson(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get studio image by name.
    /// </summary>
    /// <param name="name">Studio name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Studios/{name}/Images/{imageType}")]
    [HttpHead("Studios/{name}/Images/{imageType}", Name = "HeadStudioImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetStudioImage(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetStudio(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get studio image by name.
    /// </summary>
    /// <param name="name">Studio name.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [AllowAnonymous]
    [HttpGet("Studios/{name}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Studios/{name}/Images/{imageType}/{imageIndex}", Name = "HeadStudioImageByIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetStudioImageByIndex(
        [FromRoute, Required] string name,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int imageIndex,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
    {
        var item = _libraryManager.GetStudio(name);
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                item.Id,
                imageType,
                imageIndex,
                tag,
                format,
                maxWidth,
                maxHeight,
                percentPlayed,
                unplayedCount,
                width,
                height,
                quality,
                fillWidth,
                fillHeight,
                blur,
                backgroundColor,
                foregroundLayer,
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Get user profile image.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="400">User id not provided.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [HttpGet("UserImage")]
    [HttpHead("UserImage", Name = "HeadUserImage")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetUserImage(
        [FromQuery] Guid? userId,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format)
    {
        var requestUserId = userId ?? User.GetUserId();
        if (requestUserId.IsEmpty())
        {
            return BadRequest("UserId is required if unauthenticated");
        }

        var user = _userManager.GetUserById(requestUserId);
        if (user?.ProfileImage is null)
        {
            return NotFound();
        }

        if (!CanViewUserImage(user))
        {
            return NotFound();
        }

        var info = new ItemImageInfo
        {
            Path = user.ProfileImage.Path,
            Type = ImageType.Profile,
            DateModified = user.ProfileImage.LastModified
        };

        return await GetImageInternal(
                user.Id,
                ImageType.Profile,
                null,
                tag,
                format,
                null,
                null,
                null,
                null,
                null,
                null,
                90,
                null,
                null,
                null,
                null,
                null,
                null,
                info,
                disableCaching: true)
            .ConfigureAwait(false);
    }

    private bool IsPubliclyVisibleUser(User user)
    {
        if (user.HasPermission(PermissionKind.IsHidden) || user.HasPermission(PermissionKind.IsDisabled))
        {
            return false;
        }

        if (!_serverConfigurationManager.Configuration.IsStartupWizardCompleted)
        {
            return true;
        }

        var deviceId = User.GetDeviceId();
        if (!string.IsNullOrWhiteSpace(deviceId) && !_deviceManager.CanAccessDevice(user, deviceId))
        {
            return false;
        }

        return _networkManager.IsInLocalNetwork(HttpContext.GetNormalizedRemoteIP())
            || user.HasPermission(PermissionKind.EnableRemoteAccess);
    }

    private bool CanViewUserImage(User targetUser)
    {
        if (User.Identity?.IsAuthenticated != true)
        {
            return IsPubliclyVisibleUser(targetUser);
        }

        if (User.GetIsApiKey())
        {
            // API keys are privileged server credentials and retain their existing access.
            return true;
        }

        var callerUserId = User.GetUserId();
        if (callerUserId.IsEmpty())
        {
            return false;
        }

        var caller = _userManager.GetUserById(callerUserId);
        return caller is not null
            && (caller.HasPermission(PermissionKind.IsAdministrator)
            || callerUserId == targetUser.Id
            || IsPubliclyVisibleUser(targetUser));
    }

    /// <summary>
    /// Get user profile image.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [HttpGet("Users/{userId}/Images/{imageType}")]
    [HttpHead("Users/{userId}/Images/{imageType}", Name = "HeadUserImageLegacy")]
    [AllowAnonymous]
    [Obsolete("Kept for backwards compatibility")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public Task<ActionResult> GetUserImageLegacy(
        [FromRoute, Required] Guid userId,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
        => GetUserImage(
            userId,
            tag,
            format);

    /// <summary>
    /// Get user profile image.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [HttpGet("Users/{userId}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Users/{userId}/Images/{imageType}/{imageIndex}", Name = "HeadUserImageByIndexLegacy")]
    [AllowAnonymous]
    [Obsolete("Kept for backwards compatibility")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public Task<ActionResult> GetUserImageByIndexLegacy(
        [FromRoute, Required] Guid userId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int imageIndex,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
        => GetUserImage(
            userId,
            tag,
            format);

    /// <summary>
    /// Generates or gets the splashscreen.
    /// </summary>
    /// <param name="tag">Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <response code="200">Splashscreen returned successfully.</response>
    /// <returns>The splashscreen.</returns>
    [AllowAnonymous]
    [HttpGet("Branding/Splashscreen")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesImageFile]
    public async Task<ActionResult> GetSplashscreen(
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format)
    {
        var brandingOptions = _serverConfigurationManager.GetConfiguration<BrandingOptions>("branding");
        var isAdmin = User.IsInRole(Constants.UserRoles.Administrator);
        if (!brandingOptions.SplashscreenEnabled && !isAdmin)
        {
            return NotFound();
        }

        string splashscreenPath;

        if (!string.IsNullOrWhiteSpace(brandingOptions.SplashscreenLocation)
            && System.IO.File.Exists(brandingOptions.SplashscreenLocation))
        {
            splashscreenPath = brandingOptions.SplashscreenLocation;
        }
        else
        {
            splashscreenPath = Path.Combine(_appPaths.DataPath, "splashscreen.png");
            if (!System.IO.File.Exists(splashscreenPath))
            {
                return NotFound();
            }
        }

        var outputFormats = GetOutputFormats(format);

        TimeSpan? cacheDuration = null;
        if (!string.IsNullOrEmpty(tag))
        {
            cacheDuration = TimeSpan.FromDays(365);
        }

        var options = new ImageProcessingOptions
        {
            Image = new ItemImageInfo
            {
                Path = splashscreenPath
            },
            Height = null,
            MaxHeight = null,
            MaxWidth = null,
            FillHeight = null,
            FillWidth = null,
            Quality = 90,
            Width = null,
            Blur = null,
            BackgroundColor = null,
            ForegroundLayer = null,
            SupportedOutputFormats = outputFormats
        };

        return await GetImageResult(
                options,
                cacheDuration,
                ImmutableDictionary<string, string>.Empty,
                tag)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Uploads a custom splashscreen.
    /// The body is expected to the image contents base64 encoded.
    /// </summary>
    /// <returns>A <see cref="NoContentResult"/> indicating success.</returns>
    /// <response code="204">Successfully uploaded new splashscreen.</response>
    /// <response code="400">Error reading MimeType from uploaded image.</response>
    /// <response code="403">User does not have permission to upload splashscreen..</response>
    /// <exception cref="ArgumentException">Error reading the image format.</exception>
    [HttpPost("Branding/Splashscreen")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status413RequestEntityTooLarge)]
    [AcceptsImageFile]
    [RequestSizeLimit(MaxSplashscreenEncodedBytes)]
    public async Task<ActionResult> UploadCustomSplashscreen()
    {
        if (!TryGetImageExtensionFromContentType(Request.ContentType, out var extension))
        {
            return BadRequest("Incorrect ContentType.");
        }

        // Vector and uncommon image formats can contain active content or be unsupported
        // by the server image decoder. Keep the public splashscreen raster-only.
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp"))
        {
            return BadRequest("Unsupported image format.");
        }

        if (Request.ContentLength > MaxSplashscreenEncodedBytes)
        {
            return StatusCode(StatusCodes.Status413RequestEntityTooLarge, "Splashscreen exceeds maximum allowed size (20 MB).");
        }

        var stream = GetFromBase64Stream(Request.Body);
        await using (stream.ConfigureAwait(false))
        {
            // A unique, unpublished path keeps the previous splashscreen intact until
            // decoding, writing and the configuration commit have all succeeded.
            var filePath = Path.Combine(_appPaths.DataPath, "splashscreen-upload-" + Guid.NewGuid().ToString("N") + extension);
            var published = false;
            string? previousPath = null;
            try
            {
                var buffer = new byte[IODefaults.FileStreamBufferSize];
                var totalBytes = 0L;
                var fs = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, IODefaults.FileStreamBufferSize, FileOptions.Asynchronous);
                await using (fs.ConfigureAwait(false))
                {
                    try
                    {
                        int bytesRead;
                        while ((bytesRead = await stream.ReadAsync(buffer, Request.HttpContext.RequestAborted).ConfigureAwait(false)) > 0)
                        {
                            totalBytes += bytesRead;
                            if (totalBytes > MaxSplashscreenUploadBytes)
                            {
                                return StatusCode(StatusCodes.Status413RequestEntityTooLarge, "Splashscreen exceeds maximum allowed size (20 MB).");
                            }

                            await fs.WriteAsync(buffer.AsMemory(0, bytesRead), Request.HttpContext.RequestAborted).ConfigureAwait(false);
                        }
                    }
                    catch (FormatException)
                    {
                        return BadRequest("Invalid image data.");
                    }

                    if (totalBytes == 0)
                    {
                        return BadRequest("No image uploaded.");
                    }

                    await fs.FlushAsync(Request.HttpContext.RequestAborted).ConfigureAwait(false);
                }

                if (!HasSplashscreenImageSignature(filePath, extension))
                {
                    return BadRequest("Image data does not match ContentType.");
                }

                if (!_imageProcessor.IsImageDecodable(filePath, MaxSplashscreenPixelCount))
                {
                    return BadRequest("Invalid image data or image exceeds the maximum pixel count.");
                }

                _serverConfigurationManager.UpdateConfiguration("branding", current =>
                {
                    var options = (BrandingOptions)current;
                    previousPath = options.SplashscreenLocation;
                    return CloneBrandingWithSplashscreenPath(options, filePath);
                });
                published = true;
                if (IsManagedSplashscreenPath(previousPath, _appPaths.DataPath))
                {
                    try
                    {
                        System.IO.File.Delete(previousPath!);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogWarning(ex, "Unable to remove superseded splashscreen {Path}", previousPath);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.LogWarning(ex, "Unable to remove superseded splashscreen {Path}", previousPath);
                    }
                }

                return NoContent();
            }
            finally
            {
                if (!published && System.IO.File.Exists(filePath))
                {
                    try
                    {
                        System.IO.File.Delete(filePath);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogWarning(ex, "Unable to remove incomplete splashscreen {Path}", filePath);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.LogWarning(ex, "Unable to remove incomplete splashscreen {Path}", filePath);
                    }
                }
            }
        }
    }

    private static bool HasSplashscreenImageSignature(string path, string extension)
    {
        Span<byte> header = stackalloc byte[12];
        using var imageStream = System.IO.File.OpenRead(path);
        if (imageStream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
        {
            return false;
        }

        return extension switch
        {
            ".png" => header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            ".jpg" or ".jpeg" => header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".gif" => header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8),
            ".webp" => header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    private static bool IsManagedSplashscreenPath(string? path, string dataPath)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fileName = Path.GetFileNameWithoutExtension(path);
        if (!fileName.StartsWith("splashscreen-upload-", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(fileName["splashscreen-upload-".Length..], "N", out _))
        {
            return false;
        }

        try
        {
            var fileDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
            var normalizedDataPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataPath));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(fileDirectory, normalizedDataPath, comparison);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private static BrandingOptions CloneBrandingWithSplashscreenPath(BrandingOptions options, string? splashscreenPath)
    {
        return new BrandingOptions
        {
            LoginDisclaimer = options.LoginDisclaimer,
            CustomCss = options.CustomCss,
            DefaultTheme = options.DefaultTheme,
            SplashscreenEnabled = options.SplashscreenEnabled,
            SplashscreenLocation = splashscreenPath,
            IntroEnabled = options.IntroEnabled,
            IntroPath = options.IntroPath,
            PrebufferEnabled = options.PrebufferEnabled,
            PrebufferSizeMb = options.PrebufferSizeMb,
            AdSenseEnabled = options.AdSenseEnabled,
            AdSenseClientId = options.AdSenseClientId,
            AdSenseSlotId = options.AdSenseSlotId,
            AdSenseHoldSeconds = options.AdSenseHoldSeconds,
            AdSenseShowOnLogin = options.AdSenseShowOnLogin,
            AdSenseShowOnHome = options.AdSenseShowOnHome,
            AdSenseShowAfterIntro = options.AdSenseShowAfterIntro
        };
    }

    /// <summary>
    /// Delete a custom splashscreen.
    /// </summary>
    /// <returns>A <see cref="NoContentResult"/> indicating success.</returns>
    /// <response code="204">Successfully deleted the custom splashscreen.</response>
    /// <response code="403">User does not have permission to delete splashscreen..</response>
    [HttpDelete("Branding/Splashscreen")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult DeleteCustomSplashscreen()
    {
        string? previousPath = null;
        _serverConfigurationManager.UpdateConfiguration("branding", current =>
        {
            var options = (BrandingOptions)current;
            previousPath = options.SplashscreenLocation;
            return string.IsNullOrEmpty(previousPath)
                ? options
                : CloneBrandingWithSplashscreenPath(options, null);
        });

        if (IsManagedSplashscreenPath(previousPath, _appPaths.DataPath))
        {
            try
            {
                System.IO.File.Delete(previousPath!);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Unable to remove disabled splashscreen {Path}", previousPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Unable to remove disabled splashscreen {Path}", previousPath);
            }
        }

        return NoContent();
    }

    private ImageInfo? GetImageInfo(BaseItem item, ItemImageInfo info, int? imageIndex)
    {
        int? width = null;
        int? height = null;
        string? blurhash = null;
        long length = 0;

        try
        {
            if (info.IsLocalFile)
            {
                var fileInfo = _fileSystem.GetFileInfo(info.Path);
                length = fileInfo.Length;

                blurhash = info.BlurHash;
                width = info.Width;
                height = info.Height;

                if (width <= 0 || height <= 0)
                {
                    width = null;
                    height = null;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting image information for {Item}", item.Name);
        }

        try
        {
            return new ImageInfo
            {
                Path = info.Path,
                ImageIndex = imageIndex,
                ImageType = info.Type,
                ImageTag = _imageProcessor.GetImageCacheTag(item, info),
                Size = length,
                BlurHash = blurhash,
                Width = width,
                Height = height
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting image information for {Path}", info.Path);
            return null;
        }
    }

    private async Task<ActionResult> GetImageInternal(
        Guid itemId,
        ImageType imageType,
        int? imageIndex,
        string? tag,
        ImageFormat? format,
        int? maxWidth,
        int? maxHeight,
        double? percentPlayed,
        int? unplayedCount,
        int? width,
        int? height,
        int? quality,
        int? fillWidth,
        int? fillHeight,
        int? blur,
        string? backgroundColor,
        string? foregroundLayer,
        BaseItem? item,
        ItemImageInfo? imageInfo = null,
        bool disableCaching = false)
    {
        var cancellationToken = HttpContext.RequestAborted;

        if (percentPlayed.HasValue)
        {
            if (percentPlayed.Value <= 0)
            {
                percentPlayed = null;
            }
            else if (percentPlayed.Value >= 100)
            {
                percentPlayed = null;
            }
        }

        if (percentPlayed.HasValue)
        {
            unplayedCount = null;
        }

        if (unplayedCount.HasValue
            && unplayedCount.Value <= 0)
        {
            unplayedCount = null;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (imageInfo is null)
            {
                imageInfo = item?.GetImageInfo(imageType, imageIndex ?? 0);
            }

            if (imageInfo is null)
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug("Skipping missing image for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                return NoContent();
            }

            if (imageInfo.IsLocalFile && !System.IO.File.Exists(PathFallbackHelper.ResolveExistingFilePath(imageInfo.Path)))
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogDebug("Recovered stale local image for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug("Skipping stale local image for item {ItemId} ({ItemName}) of type {ImageType} at {ImagePath}", itemId, item?.Name, imageType, imageInfo.Path);
                return NoContent();
            }

            var outputFormats = GetOutputFormats(format);

            TimeSpan? cacheDuration = null;

            if (!string.IsNullOrEmpty(tag))
            {
                cacheDuration = TimeSpan.FromDays(365);
            }

            var responseHeaders = new Dictionary<string, string>
            {
                { "transferMode.dlna.org", "Interactive" },
                { "realTimeInfo.dlna.org", "DLNA.ORG_TLAG=*" }
            };

            try
            {
                if (!imageInfo.IsLocalFile && item is not null)
                {
                    imageInfo = await _libraryManager
                        .ConvertImageToLocal(item, imageInfo, imageIndex ?? 0, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                }

                var options = new ImageProcessingOptions
                {
                    Height = height,
                    ImageIndex = imageIndex ?? 0,
                    Image = imageInfo,
                    Item = item,
                    ItemId = itemId,
                    MaxHeight = maxHeight,
                    MaxWidth = maxWidth,
                    FillHeight = fillHeight,
                    FillWidth = fillWidth,
                    Quality = quality ?? 100,
                    Width = width,
                    PercentPlayed = percentPlayed ?? 0,
                    UnplayedCount = unplayedCount,
                    Blur = blur,
                    BackgroundColor = backgroundColor,
                    ForegroundLayer = foregroundLayer,
                    SupportedOutputFormats = outputFormats
                };

                return await GetImageResult(
                    options,
                    cacheDuration,
                    responseHeaders,
                    tag,
                    disableCaching).ConfigureAwait(false);
            }
            catch (FileNotFoundException ex)
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogDebug(ex, "Recovering missing image file for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug(ex, "Missing image file for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                return NoContent();
            }
            catch (DirectoryNotFoundException ex)
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogDebug(ex, "Recovering missing image directory for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug(ex, "Missing image directory for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                return NoContent();
            }
            catch (ResourceNotFoundException ex)
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogDebug(ex, "Recovering missing image resource for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug(ex, "Missing image resource for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                return NoContent();
            }
            catch (InvalidOperationException ex)
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogDebug(ex, "Recovering unconvertible remote image for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug(ex, "Unable to convert remote image for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                return NoContent();
            }
            catch (HttpRequestException ex)
            {
                if (attempt == 0 && await TryRecoverMissingBookPrimaryImageAsync(item, imageType, imageIndex ?? 0, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogDebug(ex, "Recovering unreachable remote image for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                    imageInfo = null;
                    continue;
                }

                _logger.LogDebug(ex, "Error downloading remote image for item {ItemId} ({ItemName}) of type {ImageType}", itemId, item?.Name, imageType);
                return NoContent();
            }
        }

        return NoContent();
    }

    internal async Task<bool> TryRecoverMissingBookPrimaryImageAsync(
        BaseItem? item,
        ImageType imageType,
        int imageIndex,
        CancellationToken cancellationToken)
    {
        if (item is not Book || imageType != ImageType.Primary || !item.SupportsRemoteImageDownloading)
        {
            return false;
        }

        try
        {
            var remoteImages = await _providerManager.GetAvailableRemoteImages(
                    item,
                    new RemoteImageQuery(string.Empty)
                    {
                        IncludeAllLanguages = true,
                        IncludeDisabledProviders = true,
                        ImageType = imageType
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            var preferredLanguage = item.PreferredMetadataLanguage;
            if (BaseItem.LibraryManager is not null && BaseItem.ConfigurationManager is not null)
            {
                preferredLanguage = item.GetPreferredMetadataLanguage();
            }
            foreach (var remoteImage in remoteImages
                .Where(image => !string.IsNullOrWhiteSpace(image.Url) && image.Type == imageType)
                .OrderByLanguageDescending(preferredLanguage))
            {
                try
                {
                    await _providerManager.SaveImage(item, remoteImage.Url, imageType, imageIndex, cancellationToken).ConfigureAwait(false);
                    var savedImage = item.GetImageInfo(imageType, imageIndex);
                    if (savedImage is not null)
                    {
                        savedImage.ProviderName = remoteImage.ProviderName;
                        savedImage.Language = remoteImage.Language;
                        await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, cancellationToken).ConfigureAwait(false);
                    }

                    _logger.LogDebug("Recovered missing book image for item {ItemId} ({ItemName}).", item.Id, item.Name);
                    return savedImage is not null;
                }
                catch (HttpRequestException ex)
                {
                    _logger.LogDebug(ex, "Error recovering book image for item {ItemId} ({ItemName}).", item.Id, item.Name);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error querying remote book images for item {ItemId} ({ItemName})", item?.Id, item?.Name);
        }

        return false;
    }

    private ImageFormat[] GetOutputFormats(ImageFormat? format)
    {
        if (format.HasValue)
        {
            return [format.Value];
        }

        return GetClientSupportedFormats();
    }

    private ImageFormat[] GetClientSupportedFormats()
    {
        var supportedFormats = Request.Headers.GetCommaSeparatedValues(HeaderNames.Accept);
        for (var i = 0; i < supportedFormats.Length; i++)
        {
            // Remove charsets etc. (anything after semi-colon)
            var type = supportedFormats[i];
            int index = type.IndexOf(';', StringComparison.Ordinal);
            if (index != -1)
            {
                supportedFormats[i] = type.Substring(0, index);
            }
        }

        var acceptParam = Request.Query[HeaderNames.Accept];

        var supportsWebP = SupportsFormat(supportedFormats, acceptParam, ImageFormat.Webp, false);

        if (!supportsWebP)
        {
            var userAgent = Request.Headers[HeaderNames.UserAgent].ToString();
            if (userAgent.Contains("crosswalk", StringComparison.OrdinalIgnoreCase)
                && userAgent.Contains("android", StringComparison.OrdinalIgnoreCase))
            {
                supportsWebP = true;
            }
        }

        var formats = new List<ImageFormat>(4);

        if (supportsWebP)
        {
            formats.Add(ImageFormat.Webp);
        }

        formats.Add(ImageFormat.Jpg);
        formats.Add(ImageFormat.Png);

        if (SupportsFormat(supportedFormats, acceptParam, ImageFormat.Gif, true))
        {
            formats.Add(ImageFormat.Gif);
        }

        return formats.ToArray();
    }

    private bool SupportsFormat(IReadOnlyCollection<string> requestAcceptTypes, string? acceptParam, ImageFormat format, bool acceptAll)
    {
        if (requestAcceptTypes.Contains(format.GetMimeType()))
        {
            return true;
        }

        if (acceptAll && requestAcceptTypes.Contains("*/*"))
        {
            return true;
        }

        // Review if this should be jpeg, jpg or both for ImageFormat.Jpg
        var normalized = format.ToString().ToLowerInvariant();
        return string.Equals(acceptParam, normalized, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ActionResult> GetImageResult(
        ImageProcessingOptions imageProcessingOptions,
        TimeSpan? cacheDuration,
        IDictionary<string, string> headers,
        string? tag,
        bool forceDisableCaching = false)
    {
        var disableCaching = forceDisableCaching || Request.Headers[HeaderNames.CacheControl].Contains("no-cache");
        var hasTag = !string.IsNullOrEmpty(tag);

        // Answer conditional requests BEFORE doing any work. The tag is a strong validator the
        // caller already computed, so a client holding this exact image can be told 304 without
        // running ProcessImage — which does the supported-image lookup, a StringBuilder + MD5 of the
        // cache key, two File.Exists and a GetLastWriteTimeUtc, and on a cache miss the actual Skia
        // encode under the parallel-encoding semaphore. A library grid of 200 posters issues 200
        // conditional requests per navigation, so this is the whole point of sending an ETag.
        // The If-Modified-Since fallback stays below because it genuinely needs dateImageModified,
        // and a stale tag for a replaced or deleted image simply will not match here.
        if (hasTag && !disableCaching)
        {
            if (ConditionalRequestHelper.MatchesIfNoneMatch(Request, $"\"{tag}\""))
            {
                Response.StatusCode = StatusCodes.Status304NotModified;
                Response.Headers.Append(HeaderNames.ETag, $"\"{tag}\"");
                Response.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);

                if (cacheDuration.HasValue)
                {
                    Response.Headers.Append(HeaderNames.CacheControl, "public, max-age=" + cacheDuration.Value.TotalSeconds + ", immutable");
                }

                return new ContentResult();
            }
        }

        var (imagePath, imageContentType, dateImageModified) = await _imageProcessor.ProcessImage(imageProcessingOptions).ConfigureAwait(false);

        foreach (var (key, value) in headers)
        {
            Response.Headers.Append(key, value);
        }

        Response.ContentType = imageContentType ?? MediaTypeNames.Text.Plain;

        // Age must describe how long the served representation has existed, which is the cache
        // entry age. dateImageModified is the *source* modification time (often years old), so
        // using it made the Age header larger than max-age on every response and forced clients
        // and proxies to treat a perfectly fresh cache entry as already stale.
        var servedAgeSeconds = Math.Max(0, Convert.ToInt64((DateTime.UtcNow - dateImageModified).TotalSeconds));
        if (cacheDuration.HasValue)
        {
            var maxAgeSeconds = Convert.ToInt64(cacheDuration.Value.TotalSeconds);
            if (maxAgeSeconds > 0 && servedAgeSeconds > maxAgeSeconds)
            {
                servedAgeSeconds = maxAgeSeconds;
            }
        }

        Response.Headers.Append(HeaderNames.Age, servedAgeSeconds.ToString(CultureInfo.InvariantCulture));
        Response.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);

        Response.Headers.ContentDisposition = "attachment";

        if (disableCaching)
        {
            Response.Headers.Append(HeaderNames.CacheControl, "no-cache, no-store, must-revalidate");
            Response.Headers.Append(HeaderNames.Pragma, "no-cache, no-store, must-revalidate");
        }
        else
        {
            if (cacheDuration.HasValue)
            {
                // When tag is provided, the URL is effectively immutable - the tag changes when the image changes
                Response.Headers.Append(HeaderNames.CacheControl, "public, max-age=" + cacheDuration.Value.TotalSeconds + ", immutable");
            }
            else
            {
                Response.Headers.Append(HeaderNames.CacheControl, "public");
            }

            Response.Headers.Append(HeaderNames.LastModified, dateImageModified.ToUniversalTime().ToString("ddd, dd MMM yyyy HH:mm:ss \"GMT\"", CultureInfo.InvariantCulture));

            // Add ETag header for stronger cache validation when tag is provided
            if (hasTag)
            {
                Response.Headers.Append(HeaderNames.ETag, $"\"{tag}\"");

                // Check If-None-Match header for ETag-based validation (preferred over If-Modified-Since)
                if (ConditionalRequestHelper.MatchesIfNoneMatch(Request, $"\"{tag}\""))
                {
                    Response.StatusCode = StatusCodes.Status304NotModified;
                    return new ContentResult();
                }
            }

            // Check If-Modified-Since header for time-based validation
            if (Request.IfModifiedSinceMatches(dateImageModified))
            {
                // Return 304 if the image has not been modified since the client's cached version
                Response.StatusCode = StatusCodes.Status304NotModified;
                return new ContentResult();
            }
        }

        imagePath = PathFallbackHelper.ResolveExistingFilePath(imagePath);
        if (!System.IO.File.Exists(imagePath))
        {
            _logger.LogDebug("Skipping image response because image file does not exist: {ImagePath}", imagePath);
            return NoContent();
        }

        return PhysicalFile(imagePath, imageContentType ?? MediaTypeNames.Text.Plain);
    }

    internal static bool TryGetImageExtensionFromContentType(string? contentType, [NotNullWhen(true)] out string? extension)
    {
        extension = null;
        if (string.IsNullOrEmpty(contentType))
        {
            return false;
        }

        if (MediaTypeHeaderValue.TryParse(contentType, out var parsedValue)
            && parsedValue.MediaType.HasValue
            && MimeTypes.IsImage(parsedValue.MediaType.Value))
        {
            extension = MimeTypes.ToExtension(parsedValue.MediaType.Value);
            return extension is not null;
        }

        return false;
    }
}
