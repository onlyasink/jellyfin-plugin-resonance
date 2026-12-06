using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Resonance.Import;
using Jellyfin.Plugin.Resonance.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Body for starting an import.</summary>
public sealed class StartImportBody
{
    /// <summary>Gets or sets the input.</summary>
    public ImportInput Input { get; set; } = new();

    /// <summary>Gets or sets the options.</summary>
    public ImportOptions Options { get; set; } = new();
}

/// <summary>Body for editing an import entry.</summary>
public sealed class ImportEntryBody
{
    /// <summary>Gets or sets the chosen track (null keeps the current match).</summary>
    public TrackInfo? Track { get; set; }

    /// <summary>Gets or sets a value indicating whether the entry is included.</summary>
    public bool Include { get; set; } = true;
}

/// <summary>Body for re-matching an entry with a custom query.</summary>
public sealed class RematchBody
{
    /// <summary>Gets or sets the query.</summary>
    public string Query { get; set; } = string.Empty;
}

/// <summary>Body for finalizing an import.</summary>
public sealed class FinalizeImportBody
{
    /// <summary>Gets or sets what to do with tracks that have no local copy ("stream", "download", "skip").</summary>
    public string? Missing { get; set; }

    /// <summary>Gets or sets a value indicating whether low-confidence matches are included.</summary>
    public bool? IncludeLowConfidence { get; set; }

    /// <summary>Gets or sets a value indicating whether the playlists are public.</summary>
    public bool? Public { get; set; }

    /// <summary>Gets or sets a value indicating whether streaming tracks are also saved to the library.</summary>
    public bool? SaveToLibrary { get; set; }

    /// <summary>Gets or sets an existing playlist to append to (single-playlist imports).</summary>
    public Guid? TargetPlaylistId { get; set; }

    /// <summary>Gets or sets new names per playlist index.</summary>
    public Dictionary<int, string>? Names { get; set; }
}

/// <summary>Imports playlists from Spotify, Apple Music, iTunes XML, CSV, M3U, JSON and plain text.</summary>
[Authorize]
public sealed class ImportController : ResonanceControllerBase
{
    private const long MaxUpload = 256L * 1024 * 1024;

    private readonly ImportService _imports;

    /// <summary>Initializes a new instance of the <see cref="ImportController"/> class.</summary>
    /// <param name="imports">Import service.</param>
    public ImportController(ImportService imports) => _imports = imports;

    /// <summary>Reads a source without matching (to list the playlists it contains).</summary>
    /// <param name="input">Input.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlist summaries.</returns>
    [HttpPost("Import/Preview")]
    [RequestSizeLimit(MaxUpload)]
    public async Task<IActionResult> Preview([FromBody] ImportInput input, CancellationToken ct)
    {
        var parsed = await _imports.PreviewAsync(input, ct).ConfigureAwait(false);
        return Json(parsed.Select((p, i) => new
        {
            index = i,
            name = p.Name,
            description = p.Description,
            image = p.Image,
            source = p.Source,
            trackCount = p.Tracks.Count,
            sample = p.Tracks.Take(5).Select(t => t.Display).ToList(),
            warnings = p.Warnings,
        }).ToList());
    }

    /// <summary>Starts an import job (URL or pasted/uploaded text).</summary>
    /// <param name="body">Body.</param>
    /// <returns>The job.</returns>
    [HttpPost("Import")]
    [RequestSizeLimit(MaxUpload)]
    public IActionResult Start([FromBody] StartImportBody body)
    {
        Validate(body.Input);
        return Json(_imports.Start(CurrentUser, body.Input, body.Options));
    }

    /// <summary>Starts an import job from an uploaded file (multipart: file, options as JSON).</summary>
    /// <param name="file">File.</param>
    /// <param name="options">Options JSON.</param>
    /// <param name="lineFormat">Optional line format for text files.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The job.</returns>
    [HttpPost("Import/Upload")]
    [RequestSizeLimit(MaxUpload)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
    public async Task<IActionResult> Upload(IFormFile file, [FromForm] string? options, [FromForm] string? lineFormat, CancellationToken ct)
    {
        string content;
        using (var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        var opts = string.IsNullOrWhiteSpace(options) ? new ImportOptions() : JsonSerializer.Deserialize<ImportOptions>(options, JsonOptions) ?? new ImportOptions();
        var input = new ImportInput { Content = content, FileName = file.FileName, LineFormat = lineFormat };
        return Json(_imports.Start(CurrentUser, input, opts));
    }

    /// <summary>Lists the caller's imports.</summary>
    /// <returns>Jobs (without entries).</returns>
    [HttpGet("Import")]
    public IActionResult List()
        => Json(_imports.List(CurrentUserId).Select(j => new
        {
            j.Id,
            j.Status,
            j.Progress,
            j.Error,
            j.InputSummary,
            j.CreatedAt,
            playlists = j.Playlists.Select(p => new { p.Name, p.PlaylistId, total = p.Entries.Count, p.LocalCount, p.StreamCount, p.MissingCount }).ToList(),
        }).ToList());

    /// <summary>Gets an import job with its entries.</summary>
    /// <param name="id">Job id.</param>
    /// <returns>Job.</returns>
    [HttpGet("Import/{id}")]
    public IActionResult Get([FromRoute] string id) => Json(_imports.Get(CurrentUserId, id));

    /// <summary>Overrides the match of an entry or excludes it.</summary>
    /// <param name="id">Job id.</param>
    /// <param name="p">Playlist index.</param>
    /// <param name="e">Entry index.</param>
    /// <param name="body">Body.</param>
    /// <returns>Entry.</returns>
    [HttpPost("Import/{id}/Entries/{p:int}/{e:int}")]
    public IActionResult UpdateEntry([FromRoute] string id, [FromRoute] int p, [FromRoute] int e, [FromBody] ImportEntryBody body)
        => Json(_imports.UpdateEntry(CurrentUserId, id, p, e, body.Track, body.Include));

    /// <summary>Re-matches an entry using a custom search query.</summary>
    /// <param name="id">Job id.</param>
    /// <param name="p">Playlist index.</param>
    /// <param name="e">Entry index.</param>
    /// <param name="body">Body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Entry.</returns>
    [HttpPost("Import/{id}/Entries/{p:int}/{e:int}/Rematch")]
    public async Task<IActionResult> Rematch([FromRoute] string id, [FromRoute] int p, [FromRoute] int e, [FromBody] RematchBody body, CancellationToken ct)
        => Json(await _imports.RematchAsync(CurrentUser, id, p, e, body.Query, ct).ConfigureAwait(false));

    /// <summary>Creates the playlists of a reviewed import.</summary>
    /// <param name="id">Job id.</param>
    /// <param name="body">Option overrides.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Job.</returns>
    [HttpPost("Import/{id}/Finalize")]
    public async Task<IActionResult> Finalize([FromRoute] string id, [FromBody] FinalizeImportBody? body, CancellationToken ct)
    {
        var user = CurrentUser;
        var job = _imports.Get(user.Id, id);
        if (body is not null)
        {
            var o = job.Options;
            o.Missing = body.Missing ?? o.Missing;
            o.IncludeLowConfidence = body.IncludeLowConfidence ?? o.IncludeLowConfidence;
            o.Public = body.Public ?? o.Public;
            o.SaveToLibrary = body.SaveToLibrary ?? o.SaveToLibrary;
            o.TargetPlaylistId = body.TargetPlaylistId ?? o.TargetPlaylistId;
            if (body.Names is not null)
            {
                foreach (var (idx, name) in body.Names)
                {
                    if (idx >= 0 && idx < job.Playlists.Count && !string.IsNullOrWhiteSpace(name))
                    {
                        job.Playlists[idx].Name = name.Trim();
                    }
                }
            }
        }

        return Json(await _imports.FinalizeAsync(user, id, ct).ConfigureAwait(false));
    }

    /// <summary>Cancels a running import.</summary>
    /// <param name="id">Job id.</param>
    /// <returns>No content.</returns>
    [HttpPost("Import/{id}/Cancel")]
    public IActionResult Cancel([FromRoute] string id)
    {
        _imports.Cancel(CurrentUserId, id);
        return NoContent();
    }

    /// <summary>Deletes an import record (not the playlists it created).</summary>
    /// <param name="id">Job id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Import/{id}")]
    public IActionResult Delete([FromRoute] string id)
    {
        _imports.Delete(CurrentUserId, id);
        return NoContent();
    }

    private static void Validate(ImportInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Url) && string.IsNullOrWhiteSpace(input.Content))
        {
            throw new ArgumentException("Provide a URL, a file or some text to import.");
        }
    }
}
