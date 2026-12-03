using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Jobs;
using TotalHomeAid.Api.Media;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Controllers;

/// <summary>
/// Photo and video uploads for jobs and chat. Upload first, then reference the returned id when
/// submitting a job or sending a message. Downloads redirect to a short-lived storage URL.
/// </summary>
[Authorize]
[Route("media")]
public sealed class MediaController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    IMediaStorage storage,
    JobAccess access,
    IOptions<StorageOptions> options,
    TimeProvider time) : ApiControllerBase(userManager)
{
    private const long MaxRequestBytes = 300L * 1024 * 1024;

    private static readonly Dictionary<string, (MediaKind Kind, string Extension)> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpeg"] = (MediaKind.Photo, ".jpg"),
        ["image/png"] = (MediaKind.Photo, ".png"),
        ["image/webp"] = (MediaKind.Photo, ".webp"),
        ["image/heic"] = (MediaKind.Photo, ".heic"),
        ["image/heif"] = (MediaKind.Photo, ".heif"),
        ["video/mp4"] = (MediaKind.Video, ".mp4"),
        ["video/quicktime"] = (MediaKind.Video, ".mov"),
    };

    /// <summary>
    /// Multipart upload: <c>file</c> (photo or video) and an optional <c>thumbnail</c> (JPEG/PNG/WebP)
    /// that the app generates, which is required for videos to show a preview.
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    [ProducesResponseType<MediaResponse>(StatusCodes.Status201Created)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Upload([FromForm] MediaUploadForm form, CancellationToken ct)
    {
        var (file, thumbnail) = (form.File, form.Thumbnail);
        var limits = options.Value;
        if (file is null || file.Length == 0) return FieldError("file", "Choose a photo or video to upload.");
        if (!Allowed.TryGetValue(file.ContentType, out var type))
        {
            return FieldError("file", "Use a JPEG, PNG, WebP or HEIC photo, or an MP4 or MOV video.");
        }
        var max = type.Kind == MediaKind.Photo ? limits.MaxPhotoBytes : limits.MaxVideoBytes;
        if (file.Length > max) return FieldError("file", $"Files of this type can be at most {max / 1024 / 1024} MB.");
        if (!await FileSignature.MatchesAsync(file, file.ContentType, ct)) return FieldError("file", "The file doesn't match its type.");

        (string ContentType, string Extension)? thumb = null;
        if (thumbnail is not null)
        {
            if (!Allowed.TryGetValue(thumbnail.ContentType, out var thumbType) || thumbType.Kind != MediaKind.Photo
                || thumbnail.ContentType.Contains("hei", StringComparison.OrdinalIgnoreCase))
            {
                return FieldError("thumbnail", "Thumbnails must be JPEG, PNG or WebP.");
            }
            if (thumbnail.Length > limits.MaxThumbnailBytes) return FieldError("thumbnail", "The thumbnail is too large.");
            if (!await FileSignature.MatchesAsync(thumbnail, thumbnail.ContentType, ct)) return FieldError("thumbnail", "The thumbnail doesn't match its type.");
            thumb = (thumbnail.ContentType, thumbType.Extension);
        }

        var me = User.GetUserId();
        var id = Guid.CreateVersion7();
        var media = new MediaFile
        {
            Id = id,
            OwnerId = me,
            Kind = type.Kind,
            ContentType = file.ContentType.ToLowerInvariant(),
            SizeBytes = file.Length,
            StorageKey = $"media/{me}/{id}{type.Extension}",
            CreatedAt = time.GetUtcNow(),
        };

        await using (var stream = file.OpenReadStream())
        {
            await storage.PutAsync(media.StorageKey, stream, media.ContentType, file.Length, ct);
        }
        if (thumb is { } t)
        {
            media.ThumbnailKey = $"media/{me}/{id}_thumb{t.Extension}";
            media.ThumbnailContentType = t.ContentType.ToLowerInvariant();
            await using var stream = thumbnail!.OpenReadStream();
            await storage.PutAsync(media.ThumbnailKey, stream, media.ThumbnailContentType, thumbnail.Length, ct);
        }

        db.MediaFiles.Add(media);
        await db.SaveChangesAsync(ct);
        var refs = JobMapper.ToRef(media);
        return Created(refs.Url, new MediaResponse(media.Id, media.Kind, media.ContentType, media.SizeBytes, refs.Url, refs.ThumbnailUrl, media.CreatedAt));
    }

    /// <summary>Redirects (302) to a short-lived download URL.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var media = await FindViewableAsync(id, ct);
        return media is null ? NotFoundMedia() : Redirect(await storage.GetDownloadUrlAsync(media.StorageKey, ct));
    }

    /// <summary>Redirects to the thumbnail; photos without one fall back to the full image.</summary>
    [HttpGet("{id:guid}/thumbnail")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public async Task<IActionResult> Thumbnail(Guid id, CancellationToken ct)
    {
        var media = await FindViewableAsync(id, ct);
        if (media is null) return NotFoundMedia();
        var key = media.ThumbnailKey ?? (media.Kind == MediaKind.Photo ? media.StorageKey : null);
        return key is null
            ? ApiProblem(StatusCodes.Status404NotFound, "No thumbnail", "This video was uploaded without a thumbnail.")
            : Redirect(await storage.GetDownloadUrlAsync(key, ct));
    }

    /// <summary>Deletes your own upload that isn't used by a job or message yet.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var media = await db.MediaFiles.SingleOrDefaultAsync(m => m.Id == id && m.OwnerId == User.GetUserId(), ct);
        if (media is null) return NotFoundMedia();
        if (media.AttachedAt is not null) return ApiProblem(StatusCodes.Status409Conflict, "Already in use", "Photos on a submitted job or sent message can't be deleted.");

        db.MediaFiles.Remove(media);
        await db.SaveChangesAsync(ct);
        await storage.DeleteAsync(media.StorageKey, ct);
        if (media.ThumbnailKey is not null) await storage.DeleteAsync(media.ThumbnailKey, ct);
        return NoContent();
    }

    private async Task<MediaFile?> FindViewableAsync(Guid id, CancellationToken ct)
    {
        var media = await db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, ct);
        return media is not null && await access.CanViewMediaAsync(media, User.GetUserId(), User.IsInRole(Roles.Contractor), ct)
            ? media : null;
    }

    private ObjectResult NotFoundMedia() => ApiProblem(StatusCodes.Status404NotFound, "Media not found");
}

public sealed class MediaUploadForm
{
    /// <summary>The photo or video.</summary>
    [FromForm(Name = "file")] public IFormFile? File { get; init; }

    /// <summary>Optional preview image (JPEG, PNG or WebP). Needed for videos.</summary>
    [FromForm(Name = "thumbnail")] public IFormFile? Thumbnail { get; init; }
}
