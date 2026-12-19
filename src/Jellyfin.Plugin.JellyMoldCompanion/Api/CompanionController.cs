using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Mime;
using System.Reflection;
using System.Text;
using JellyMoldCompanion.Api;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyMoldCompanion.Api;

/// <summary>
/// The API for apps (design §9), under <c>/JellyMold/v1</c>.
///
/// Every endpoint needs a signed-in user under Jellyfin's ordinary policy, never the admin one; the user is the
/// caller's own sign-in, read from its claim and never from a path or a body. A <c>UserId</c> is honoured only for
/// admins. No GET changes anything, and every input is bounded.
/// </summary>
[ApiController]
[Authorize]
[Route("JellyMold/v1")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class CompanionController : CompanionControllerBase
{
    public const int ApiVersion = 1;
    private const int MaxPage = 500;

    private readonly CompanionService _companion;
    private readonly Imports.ImportService _imports;
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.PictureCropMeasurer _measurer;
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.RatingsFetcher _ratings;
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.UpdateRestarter _updates;
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.TraktLink _trakt;
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.TitleLookup _titles;

    public CompanionController(CompanionService companion, Imports.ImportService imports,
        global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.PictureCropMeasurer measurer,
        global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.RatingsFetcher ratings,
        global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.UpdateRestarter updates,
        global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.TraktLink trakt,
        global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.TitleLookup titles)
    {
        _companion = companion;
        _imports = imports;
        _measurer = measurer;
        _ratings = ratings;
        _updates = updates;
        _trakt = trakt;
        _titles = titles;
    }

    // — Discovery (§9.2) —

    /// <summary>Whether the plugin is here, what it can do, and the rules it counts by. 404 means no plugin.</summary>
    [HttpGet("Info")]
    public ActionResult<object> Info()
    {
        var caller = CallerId;
        var user = caller is { } id ? _companion.Queries.User(id) : null;
        var settings = CompanionService.Settings;
        var rules = _companion.Host.Rules(settings);
        var scope = global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.JellyfinHost.Scope(settings);
        var update = _updates.Plan;
        var trakt = _trakt.For(caller);
        return new
        {
            Name = "JellyMold Companion",
            PluginVersion = typeof(CompanionController).Assembly.GetName().Version?.ToString(),
            Release = typeof(CompanionController).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            ApiVersion,
            // "ratings" only while there is an MDBList key MDBList has accepted, so an app offers its sources only where
            // they can be given (§16 idea 13). "hlsSubtitles": the HLS master with subtitles that keep time (idea 14).
            // "reviews": each person's own ratings and short reviews (idea 17).
            Features = new[]
            {
                "history", "summary", "changes", "clientSessions", "export", "sessions", "imports",
                "store", "household", "quiz", "segments", "home", "pictureCrop", "statsPage", "hlsSubtitles", "reviews",
                // A person's ratings and history from other servers, kept here (§7a): POST /Reviews, POST /History/OtherServers.
                "reviewsByTitle", "otherServerHistory",
                // Seasons rated as well as films, episodes and series (0.13.0): the app offers its Season tab only where listed.
                "seasonReviews",
                // Summary, Films and Series for a period (From, To), and GET /Days for a calendar or a chart (2026-12-10).
                "statsPeriods",
                // GET /RemoteAccess: how this server is reached from outside, for the app's Remote access page (2026-12-11).
                "remoteAccess",
            }.Concat(_ratings.Offering ? ["ratings"] : Array.Empty<string>())
                // "episodeNotifications" while the plugin tells JellyMold apps about new episodes (§16 idea 16): the app
                // offers its "Each episode" switch only where it is listed.
                .Concat(global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.EpisodeNotifier.On ? ["episodeNotifications"] : Array.Empty<string>())
                // "titleSearch" where the server's TMDb provider can be asked: films and shows outside the library, for
                // rating something watched elsewhere (/Titles/Search, /Titles/Series/{tmdbId}/Seasons).
                .Concat(_titles.Offering ? ["titleSearch"] : Array.Empty<string>()),
            Server = new
            {
                Version = typeof(MediaBrowser.Controller.IServerApplicationHost).Assembly.GetName().Version?.ToString(3),
                IdleStopGuessFixedUpstream = global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.IdleGuessCorrector.FixedUpstream,
                // The clock Jellyfin keeps an account's allowed hours by (§16 idea 15).
                TimeZone = global::JellyMoldCompanion.Model.ServerClock.IanaZone(TimeZoneInfo.Local),
                UtcOffsetSeconds = global::JellyMoldCompanion.Model.ServerClock.OffsetSeconds(TimeZoneInfo.Local, DateTimeOffset.UtcNow),
            },
            Recording = _companion.Recording.IsRecording,
            // A newer version installed and waiting for Jellyfin to restart, and what the plugin will do about it (§13a).
            Update = new
            {
                Waiting = update.Waiting?.ToString(),
                RestartAt = update.Next?.UtcDateTime,
                NoRestart = update.Never switch
                {
                    global::JellyMoldCompanion.Updates.NoRestart.Off => "off",
                    global::JellyMoldCompanion.Updates.NoRestart.PlaybackReporting => "playbackReporting",
                    global::JellyMoldCompanion.Updates.NoRestart.Tried => "tried",
                    _ => null,
                },
            },
            Rules = new
            {
                CompletionPercent = rules.MaxResumePercent,
                AudioBookCompletionMinutesLeft = rules.MaxAudiobookResumeMinutes,
                MusicListenedFraction = rules.MusicListenedFraction,
                MusicListenedSeconds = rules.MusicListenedCap.TotalSeconds,
                MinimumVideoSeconds = rules.MinimumVideo.TotalSeconds,
                MinimumMusicSeconds = rules.MinimumMusic.TotalSeconds,
                MinimumAudioBookSeconds = rules.MinimumAudioBook.TotalSeconds,
                RecordedKinds = scope.Kinds.Select(k => k.ToString()).OrderBy(k => k).ToList(),
            },
            // How long a review's words may be (§16 idea 17), so an app can fit them to an older server: absent before
            // 0.10.1, where the limit was 280; 700 to 0.14.0; from 0.15.0 a guard only, as reviews brought in from
            // Letterboxd are kept whole (JellyMold still lets a person type 700, and shows that much).
            Reviews = new { TextCharacters = global::JellyMoldCompanion.AppData.Reviews.MaxTextCharacters },
            You = new
            {
                UserId = caller,
                IsAdmin = CallerIsAdmin,
                Recorded = caller is { } c && scope.Records(c),
                RecordingSince = user?.RecordingSince?.UtcDateTime,
                // Jellyfin's Trakt plugin, for sending a rating to Trakt through it (§16 idea 17): whether it is running
                // here, and whether this person has linked their Trakt account to it — which its own calls tell admins only.
                Trakt = new { trakt.Installed, trakt.Linked },
            },
        };
    }

    // — The stats page in one request —

    /// <summary>
    /// The stats page's figures, for all time or, with <c>From</c> and <c>To</c>, a period (2026-12-10): each viewing in it
    /// by when it finished, or else was last watched. Films and Series take the same.
    /// </summary>
    [HttpGet("Summary")]
    public ActionResult<Summary> Summary([FromQuery] string? tz, [FromQuery, Range(1, 50)] int recent = 5,
        [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        if (!TryPeriod(from, to, out var period, out var wrong))
        {
            return wrong!;
        }

        return _companion.Queries.Summary(user, Zone(tz), recent, _companion.Host, DateTimeOffset.UtcNow, period);
    }

    [HttpGet("Films")]
    public ActionResult<Page<FilmRow>> Films([FromQuery] string order = "recent", [FromQuery, Range(0, int.MaxValue)] int startIndex = 0,
        [FromQuery, Range(1, MaxPage)] int limit = 100, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null,
        [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        if (!TryPeriod(from, to, out var period, out var wrong))
        {
            return wrong!;
        }

        return _companion.Queries.Films(user, order, startIndex, limit, period);
    }

    [HttpGet("Series")]
    public ActionResult<Page<SeriesRow>> Series([FromQuery] string order = "recent", [FromQuery, Range(0, int.MaxValue)] int startIndex = 0,
        [FromQuery, Range(1, MaxPage)] int limit = 100, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null,
        [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        if (!TryPeriod(from, to, out var period, out var wrong))
        {
            return wrong!;
        }

        return _companion.Queries.Series(user, order, startIndex, limit, _companion.Host, period);
    }

    /// <summary>
    /// The watch history a day at a time, for the stats page's calendar and chart (2026-12-10): each 04:00-to-04:00 day in
    /// <c>Tz</c> with a film or an episode on it, and each title once a day. <c>From</c> and <c>To</c> are days,
    /// <c>2026-12-01</c>, the first in and the second out; without them, every day.
    /// </summary>
    [HttpGet("Days")]
    public ActionResult<object> Days([FromQuery] string? tz, [FromQuery] string? from = null, [FromQuery] string? to = null,
        [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        DateOnly? first = null, end = null;
        foreach (var (name, text) in new[] { ("From", from), ("To", to) })
        {
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return Problem(StatusCodes.Status400BadRequest, $"{name} is a day, such as 2026-12-01.");
            }

            if (name == "From")
            {
                first = day;
            }
            else
            {
                end = day;
            }
        }

        if (first is { } f && end is { } e && e <= f)
        {
            return Problem(StatusCodes.Status400BadRequest, "To comes after From.");
        }

        return new { Days = _companion.Queries.Days(user, Zone(tz), first, end) };
    }

    /// <summary>A period from a request's <c>From</c> and <c>To</c>: all time without either, a 400 where To is not after From.</summary>
    private bool TryPeriod(DateTime? from, DateTime? to, out StatsPeriod period, out ActionResult? wrong)
    {
        period = new StatsPeriod(Utc(from), Utc(to));
        wrong = period is { From: { } f, To: { } t } && t <= f
            ? Problem(StatusCodes.Status400BadRequest, "To comes after From.")
            : null;
        return wrong is null;
    }

    // — History —

    [HttpGet("History")]
    public ActionResult<Page<HistoryEntry>> History([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? kind,
        [FromQuery, Range(0, int.MaxValue)] int startIndex = 0, [FromQuery, Range(1, MaxPage)] int limit = 100, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        var kinds = new List<MediaKind>();
        foreach (var name in (kind ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<MediaKind>(name, ignoreCase: true, out var parsed) || parsed is MediaKind.Series or MediaKind.Season)
            {
                return Problem(StatusCodes.Status400BadRequest, $"Unknown kind '{name}'. Use Movie, Episode, Video, Audio or AudioBook.");
            }

            kinds.Add(parsed);
        }

        return _companion.Queries.History(user, Utc(from), Utc(to), kinds, startIndex, limit);
    }

    [HttpGet("Items/{itemId}/History")]
    public ActionResult<object> ItemHistory([FromRoute, Required] Guid itemId, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        var (entries, sessions) = _companion.Queries.ItemHistory(user, itemId);
        return new { Entries = entries, Sessions = sessions };
    }

    /// <summary>The change feed (§9.4): everything changed since the token given, and a token for next time.</summary>
    [HttpGet("Changes")]
    public ActionResult<ChangeFeed> Changes([FromQuery] string? since, [FromQuery, Range(1, MaxPage)] int limit = MaxPage, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        if (since is { Length: > 200 })
        {
            return Problem(StatusCodes.Status400BadRequest, "That is not a change token.");
        }

        return _companion.Queries.Changes(user, since, limit);
    }

    // — Sessions: the diagnostics —

    [HttpGet("Sessions")]
    public ActionResult<Page<SessionEntry>> Sessions([FromQuery] Guid? itemId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery, Range(0, int.MaxValue)] int startIndex = 0, [FromQuery, Range(1, MaxPage)] int limit = 100, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        return _companion.Queries.Sessions(user, itemId, Utc(from), Utc(to), startIndex, limit);
    }

    [HttpGet("Sessions/{sessionId}")]
    public ActionResult<object> Session([FromRoute, Required] Guid sessionId, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        return _companion.Queries.Session(user, sessionId) is { } found
            ? new { found.Session, found.Events }
            : NotFound();
    }

    // — Watching done offline (§9.3) —

    public sealed record ClientSessionsRequest
    {
        [Required]
        [MaxLength(200)]
        public required IReadOnlyList<ClientSessionInput> Sessions { get; init; }
    }

    [HttpPost("ClientSessions")]
    [Consumes(MediaTypeNames.Application.Json)]
    public async Task<ActionResult<object>> ClientSessions([FromBody, Required] ClientSessionsRequest request, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        if (request.Sessions.Count > 200)
        {
            return Problem(StatusCodes.Status400BadRequest, "At most 200 sessions a request.");
        }

        if (_companion.Host.Person(user) is not { } person)
        {
            return Problem(StatusCodes.Status400BadRequest, "No such user.");
        }

        var submission = new ClientSessionSubmission(DateTimeOffset.UtcNow)
        {
            User = person,
            Sessions = request.Sessions.Select(s => (s, _companion.Host.SnapshotById(s.ItemId))).ToList(),
        };
        var outcomes = await _companion.Recording.SubmitClientSessions(submission).ConfigureAwait(false);
        return new { Results = outcomes };
    }

    // — Export —

    /// <summary>The caller's whole history as JSON or CSV. An admin may pass a <c>UserId</c>, or <c>all=true</c> for everyone.</summary>
    [HttpGet("Export")]
    public ActionResult Export([FromQuery] string format = "json", [FromQuery] Guid? userId = null, [FromQuery] bool all = false)
    {
        IReadOnlyList<Guid> people;
        if (all)
        {
            if (!CallerIsAdmin)
            {
                return Problem(StatusCodes.Status403Forbidden, "Only an administrator can export everyone's history.");
            }

            // Everyone recorded, and anyone who is not but has reviews here.
            people = _companion.Queries.Users().Select(u => u.UserId).Union(_companion.Queries.Reviewers()).ToList();
        }
        else if (TryResolve(userId, out var user, out var refusal))
        {
            people = [user];
        }
        else
        {
            return refusal!;
        }

        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var stream = new MemoryStream();
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true))
            {
                _companion.Queries.ExportCsv(writer, people);
            }

            stream.Position = 0;
            return File(stream, "text/csv", $"jellymold-history-{stamp}.csv");
        }

        if (!string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return Problem(StatusCodes.Status400BadRequest, "Format is json or csv.");
        }

        _companion.Queries.ExportJson(stream, people);
        stream.Position = 0;
        return File(stream, MediaTypeNames.Application.Json, $"jellymold-history-{stamp}.json");
    }

    // — Imports (§8) —

    /// <summary>The sources, and whether each can be used here and now.</summary>
    [HttpGet("Imports/Sources")]
    public ActionResult<object> ImportSourcesAvailable() => new[]
    {
        new { Source = ImportSourceNames.Jellyfin, Available = true, ServerWide = false, NeedsFile = false,
            Description = "Jellyfin's own watch state: everything already watched, as the baseline. Taken for everyone automatically." },
        new { Source = ImportSourceNames.PlaybackReporting, Available = CallerIsAdmin && _companion.Host.PlaybackReportingDatabase is not null,
            ServerWide = true, NeedsFile = false,
            Description = "Playback Reporting's database on this server: real dates and seconds for everyone's plays. Admin only." },
        new { Source = ImportSourceNames.TraktExport, Available = true, ServerWide = false, NeedsFile = true,
            Description = "A Trakt export (the history or watched JSON files)." },
        new { Source = ImportSourceNames.Letterboxd, Available = true, ServerWide = false, NeedsFile = true,
            Description = "Letterboxd's export: the zip, or its diary.csv, watched.csv, ratings.csv or reviews.csv. History, "
                + "ratings and reviews. Movies only, matched by title and year, and through TMDB." },
        new { Source = ImportSourceNames.Csv, Available = true, ServerWide = false, NeedsFile = true,
            Description = "A CSV with the columns in the API document." },
        new { Source = ImportSourceNames.Plex, Available = CallerIsAdmin, ServerWide = true, NeedsFile = false,
            Description = "A Plex server's history, everyone's, after signing in with Plex as its owner. Movies and TV. Admin only." },
    };

    /// <summary>Imports, newest first: the caller's own, or — for an admin passing <c>all=true</c> — every one, server-wide ones included.</summary>
    [HttpGet("Imports")]
    public ActionResult<object> ImportList([FromQuery] Guid? userId = null, [FromQuery] bool all = false)
    {
        if (all)
        {
            return CallerIsAdmin
                ? new { Items = _companion.Queries.Imports(null) }
                : Problem(StatusCodes.Status403Forbidden, "Only an administrator can list everyone's imports.");
        }

        return TryResolve(userId, out var user, out var refusal) ? new { Items = _companion.Queries.Imports(user) } : refusal!;
    }

    /// <summary>
    /// Reads a source and reports what importing it would add — nothing is written until it is committed. For the file
    /// sources, the request body is the file itself (at most 20 MB).
    /// </summary>
    /// <param name="unstarredAsHalfStar">Letterboxd: bring in reviews with no stars at half a star, rather than leave them out.</param>
    [HttpPost("Imports/{source}/Preview")]
    [RequestSizeLimit(Imports.ImportService.MaxFileBytes)]
    public async Task<ActionResult<object>> PreviewImport([FromRoute, Required] string source, [FromQuery] Guid? userId = null,
        [FromQuery] bool unstarredAsHalfStar = false)
    {
        Guid? person = null;
        if (global::JellyMoldCompanion.Import.ImportSources.IsServerWide(source))
        {
            if (!CallerIsAdmin)
            {
                return Problem(StatusCodes.Status403Forbidden, "Only an administrator can import a server-wide source.");
            }
        }
        else if (TryResolve(userId, out var user, out var refusal))
        {
            person = user;
        }
        else
        {
            return refusal!;
        }

        // The file as the request body (Content-Type text/csv or application/json), or as a multipart form's file.
        using var file = new MemoryStream();
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync().ConfigureAwait(false);
            if (form.Files.FirstOrDefault() is { } upload)
            {
                await upload.CopyToAsync(file).ConfigureAwait(false);
            }
            else if (!global::JellyMoldCompanion.Import.ImportSources.IsServerWide(source) && source != global::JellyMoldCompanion.Import.ImportSources.Jellyfin)
            {
                return Problem(StatusCodes.Status400BadRequest,
                    "Send the file as the request body (Content-Type text/csv or application/json), or as a file in a multipart form.");
            }
        }
        else
        {
            await Request.Body.CopyToAsync(file).ConfigureAwait(false);
        }

        file.Position = 0;
        try
        {
            return await _imports.Preview(source, person, file.Length > 0 ? file : null, unstarredAsHalfStar, HttpContext.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (global::JellyMoldCompanion.Import.ImportException e)
        {
            return Problem(StatusCodes.Status400BadRequest, e.Message);
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or System.IO.InvalidDataException)
        {
            return Problem(StatusCodes.Status400BadRequest, "That file could not be read: " + e.Message);
        }
    }

    [HttpPost("Imports/{importId}/Commit")]
    public async Task<ActionResult<object>> CommitImport([FromRoute, Required] Guid importId) =>
        await OnImport(importId, async () => await _imports.Commit(importId).ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>
    /// Undoes an import: its entries stop counting (they are kept, marked undone), and whatever it replaced counts again.
    /// Ratings it brought in are taken back, unless the person has rated or deleted them since.
    /// </summary>
    [HttpPost("Imports/{importId}/Undo")]
    public async Task<ActionResult<object>> UndoImport([FromRoute, Required] Guid importId) =>
        await OnImport(importId, async () =>
        {
            var undone = await _imports.Undo(importId).ConfigureAwait(false);
            return new { Undone = undone.Viewings, ReviewsUndone = undone.Reviews };
        }).ConfigureAwait(false);

    /// <summary>Something done to an existing import: allowed to its own person and to admins.</summary>
    private async Task<ActionResult<object>> OnImport(Guid importId, Func<Task<object>> action)
    {
        var import = _companion.Queries.ImportById(importId);
        if (import is null)
        {
            return NotFound();
        }

        if (!CallerIsAdmin && (import.UserId is null || import.UserId != CallerId))
        {
            return Problem(StatusCodes.Status403Forbidden, "That import is not yours.");
        }

        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (global::JellyMoldCompanion.Import.ImportException e)
        {
            return Problem(StatusCodes.Status409Conflict, e.Message);
        }
    }

    private static class ImportSourceNames
    {
        public const string Jellyfin = global::JellyMoldCompanion.Import.ImportSources.Jellyfin;
        public const string PlaybackReporting = global::JellyMoldCompanion.Import.ImportSources.PlaybackReporting;
        public const string TraktExport = global::JellyMoldCompanion.Import.ImportSources.TraktExport;
        public const string Letterboxd = global::JellyMoldCompanion.Import.ImportSources.Letterboxd;
        public const string Csv = global::JellyMoldCompanion.Import.ImportSources.Csv;
        public const string Plex = global::JellyMoldCompanion.Import.ImportSources.Plex;
    }

    // — Admin (§11) —

    [HttpGet("Admin/Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<object> Status()
    {
        var database = _companion.Database;
        return new
        {
            Recording = _companion.Recording.IsRecording,
            Problem = _companion.StartupError ?? database.Problem,
            database.FilePath,
            database.IsReadOnly,
            SchemaVersion = global::JellyMoldCompanion.Storage.HistoryDatabase.SchemaVersion,
            QueueLength = _companion.Recording.Pending,
            OpenSessions = _companion.Recording.OpenSessions,
            Counts = SafeStatus(),
            PictureCrop = SafePictureCrop(),
            Ratings = SafeRatings(),
            Backups = database.ListBackups().Select(b => new { Name = Path.GetFileName(b.Path), TakenAt = b.TakenAt.UtcDateTime, b.Bytes }),
            People = _companion.Queries.Users().Select(u => new
            {
                u.UserId,
                u.Name,
                RecordingSince = u.RecordingSince?.UtcDateTime,
                DeletedAt = u.DeletedAt?.UtcDateTime,
            }),
        };
    }

    [HttpPost("Admin/Backups")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<object> BackUpNow()
    {
        var path = _companion.Database.Backup();
        return new { Name = Path.GetFileName(path) };
    }

    private object? SafePictureCrop()
    {
        try
        {
            return new
            {
                Measuring = CompanionService.Settings.MeasurePictureCrop,
                _measurer.Problem,
                _measurer.Waiting,
                Counts = _measurer.Queries.Counts(),
            };
        }
        catch (Exception e)
        {
            return new { Error = e.Message };
        }
    }

    /// <summary>The ratings' state for the settings page. Never the key itself.</summary>
    private object? SafeRatings()
    {
        try
        {
            var today = _ratings.Today;
            return new
            {
                Fetching = CompanionService.Settings.FetchRatings,
                HasKey = !string.IsNullOrWhiteSpace(CompanionService.Settings.MdbListApiKey),
                Key = _ratings.KeyState.ToString(),
                _ratings.Offering,
                _ratings.Waiting,
                UsedToday = today.Used,
                DailyLimit = today.Limit,
                SpentToday = today.Spent,
                Counts = _ratings.Queries.Counts(),
            };
        }
        catch (Exception e)
        {
            return new { Error = e.Message };
        }
    }

    /// <summary>Admin only: check the MDBList key now, as the settings page does straight after saving.</summary>
    [HttpPost("Admin/Ratings/CheckKey")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<object>> CheckRatingsKey(CancellationToken token)
    {
        await _ratings.EnsureKeyChecked(token, force: true).ConfigureAwait(false);
        return SafeRatings()!;
    }

    private object? SafeStatus()
    {
        try
        {
            return _companion.Queries.Status();
        }
        catch (Exception e)
        {
            return new { Error = e.Message };
        }
    }

    // — Inputs —

    private static TimeZoneInfo Zone(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && id.Length <= 64)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.Utc;
    }

    private static DateTimeOffset? Utc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Unspecified } v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)),
        { } v => new DateTimeOffset(v.ToUniversalTime()),
    };
}
