using System.Text;
using Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Recording;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Imports;

/// <summary>
/// Builds an import's candidates from its source (design §8) and hands them to the recorder's queue to preview,
/// commit or undo — and, on its own, takes each person's install-time baseline from Jellyfin's watch state (§8.2):
/// once, a little after the server starts, and for anyone added later.
/// </summary>
public sealed class ImportService : IHostedService, IDisposable
{
    /// <summary>
    /// The most a file import may be — a decade of daily Letterboxd entries is well under a megabyte, and its whole
    /// export, reviews and all, a few.
    /// </summary>
    public const int MaxFileBytes = 20 * 1024 * 1024;

    /// <summary>TMDB is asked about this many films at once, for a Letterboxd export's films not found by title.</summary>
    private const int LookupsAtOnce = 4;

    /// <summary>After this long, a Letterboxd preview stops looking films up on TMDB and keeps the rest with their title alone.</summary>
    private static readonly TimeSpan LookupBudget = TimeSpan.FromMinutes(4);

    private readonly CompanionService _companion;
    private readonly TitleLookup _titles;
    private readonly PlexSignIn _plex;
    private readonly ILogger<ImportService> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _baselines;

    public ImportService(CompanionService companion, TitleLookup titles, PlexSignIn plex, ILogger<ImportService> logger)
    {
        _companion = companion;
        _titles = titles;
        _plex = plex;
        _logger = logger;
    }

    private JellyfinHost Host => _companion.Host;

    private CountingRules Rules => Host.Rules(CompanionService.Settings);

    /// <summary>Builds the candidates for a source. <paramref name="file"/> is the uploaded file, for the file sources.</summary>
    public (IReadOnlyList<ImportCandidate> Candidates, IReadOnlyList<string> Notes) Candidates(string source, Guid? userId, Stream? file)
    {
        var person = userId is { } id ? Host.Person(id) : null;
        switch (source)
        {
            case ImportSources.Jellyfin:
                return (Host.WatchState(Who(person).Id, Rules), []);

            case ImportSources.PlaybackReporting:
            {
                var path = Host.PlaybackReportingDatabase
                           ?? throw new ImportException("Playback Reporting's database is not on this server.");
                var rows = PlaybackReportingSource.Read(path, TimeZoneInfo.Local);
                var notes = new List<string>
                {
                    $"{rows.Count} plays read from Playback Reporting, in the server's time zone ({TimeZoneInfo.Local.Id}).",
                    "Playback Reporting kept only the first person on a shared play, and never plays under about 20 seconds.",
                };
                return (PlaybackReportingSource.Assemble(rows, Host.SnapshotById, id => Host.Person(id)?.Name, Rules), notes);
            }

            case ImportSources.TraktExport:
                return (TraktExportSource.Read(Upload(file), Who(person).Id, person!.Name, Host.BuildLibraryIndex(), Rules), []);

            case ImportSources.Letterboxd:
                throw new InvalidOperationException("A Letterboxd import is built by LetterboxdAsync.");

            case ImportSources.Plex:
                throw new InvalidOperationException("A Plex import is built by PlexAsync.");

            case ImportSources.Csv:
                return (CsvSource.Read(Reader(Upload(file)), Who(person).Id, person!.Name, Host.BuildLibraryIndex(), Rules), []);

            default:
                throw new ImportException($"There is no import source called '{source}'.");
        }

        static RecordedUser Who(RecordedUser? person) => person ?? throw new ImportException("No such person on this server.");
        static Stream Upload(Stream? file) => file ?? throw new ImportException("This import needs a file.");
        static TextReader Reader(Stream file) => new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
    }

    /// <summary>
    /// A Letterboxd export's history, ratings and reviews (§8.5). Films the library does not have under Letterboxd's
    /// title and year are looked up on TMDB first, through the server's own provider, so a film under another title is
    /// found and one not here is kept with its id. Done before the recorder is asked, so its thread never waits on TMDB.
    /// </summary>
    public async Task<(IReadOnlyList<ImportCandidate> Viewings, IReadOnlyList<ImportReviewCandidate> Reviews, IReadOnlyList<string> Notes)>
        LetterboxdAsync(Guid? userId, Stream? file, bool unstarredAsHalfStar, CancellationToken token)
    {
        var person = (userId is { } id ? Host.Person(id) : null) ?? throw new ImportException("No such person on this server.");
        var export = LetterboxdExport.Read(file ?? throw new ImportException("This import needs a file."));
        var library = Host.BuildLibraryIndex();
        var none = new Dictionary<string, string>();
        var missing = export.Films().Where(f => library.Film(none, f.Title, f.Year) is null).ToList();

        var notes = new List<string> { "Letterboxd gives no provider ids, so movies are matched by title and year." };
        var found = new LetterboxdTitles.Found(new Dictionary<string, IReadOnlyDictionary<string, string>>(), 0, 0, false, 0);
        if (missing.Count > 0 && _titles.Offering)
        {
            found = await LetterboxdTitles.IdentifyAsync(_titles, missing, LookupsAtOnce, LookupBudget, token).ConfigureAwait(false);
            var inLibrary = found.Ids.Count(f => library.Film(f.Value, null, null) is not null);
            notes.Add(found.Unavailable
                ? "TMDB could not be asked, so movies not found here by title are kept with their title alone."
                : $"{missing.Count} not found here by title were looked up on TMDB: {found.Ids.Count} found"
                  + (inLibrary > 0 ? $", {inLibrary} of them in this library under another title." : "."));
            if (found.NotAsked > 0 && !found.Unavailable)
            {
                notes.Add($"{found.NotAsked} were not looked up, as it was taking too long: they are kept with their title alone.");
            }

            _logger.LogInformation(
                "JellyMold Companion looked up {Asked} Letterboxd films on TMDB for {Name}: {Found} found, {Unanswered} unanswered",
                found.Asked, person.Name, found.Ids.Count, found.Unanswered);
        }
        else if (missing.Count > 0)
        {
            notes.Add("This server's TMDb provider could not be found, so movies not found here by title are kept with their title alone.");
        }

        var (viewings, reviews) = LetterboxdSource.Build(export, person.Id, person.Name, library, found.Ids, Rules,
            unstarredAsHalfStar, DateTimeOffset.UtcNow);
        if (reviews.Any(r => r.Text is { Length: > 700 }))
        {
            notes.Add("Reviews are kept whole. JellyMold shows the first 700 characters of a longer one.");
        }

        return (viewings, reviews, notes);
    }

    /// <summary>What a Plex import is asked to bring in (§8.7): the server, and which Plex account goes to whom here.</summary>
    public sealed record PlexChoice(string ServerId, IReadOnlyList<PlexChoicePair> Pairs);

    /// <summary>
    /// A Plex account's plays, for a person here. Accounts left out are not imported. The person's id is taken as text:
    /// Jellyfin writes ids without dashes, which the JSON reader's own Guid reading refuses.
    /// </summary>
    public sealed record PlexChoicePair(long AccountId, string UserId);

    /// <summary>
    /// Everyone's plays on a Plex server the admin owns, for the people here their accounts are paired with (§8.7). The
    /// items they name are asked about first, for their provider ids, before the recorder is asked.
    /// </summary>
    public async Task<(IReadOnlyList<ImportCandidate> Candidates, IReadOnlyList<string> Notes)> PlexAsync(Stream? body, CancellationToken token)
    {
        PlexChoice? choice;
        try
        {
            choice = body is null ? null : await System.Text.Json.JsonSerializer.DeserializeAsync<PlexChoice>(body,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }, token).ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException)
        {
            choice = null;
        }

        if (choice is null || string.IsNullOrWhiteSpace(choice.ServerId) || choice.Pairs is null)
        {
            throw new ImportException("Say which Plex server, and which Plex account goes to whom: { ServerId, Pairs: [{ AccountId, UserId }] }.");
        }

        var pairs = new List<PlexSource.Pair>();
        foreach (var pair in choice.Pairs.GroupBy(p => p.AccountId).Select(g => g.First()))
        {
            var person = (Guid.TryParse(pair.UserId, out var userId) ? Host.Person(userId) : null)
                         ?? throw new ImportException("A Plex account is paired with someone not on this server.");
            pairs.Add(new PlexSource.Pair(pair.AccountId, person.Id, person.Name));
        }

        if (pairs.Count == 0)
        {
            throw new ImportException("No Plex account is paired with anyone here, so there is nothing to import.");
        }

        var server = await _plex.Open(choice.ServerId, token).ConfigureAwait(false);
        var paired = pairs.Select(p => p.AccountId).ToHashSet();
        var items = await _plex.Items(server, server.Plays.Where(p => paired.Contains(p.AccountId)), token).ConfigureAwait(false);
        var (candidates, notes) = PlexSource.Build(server.Server.Id, server.Server.Name, server.Plays, items, pairs,
            Host.BuildLibraryIndex(), Rules);
        _logger.LogInformation(
            "JellyMold Companion read {Plays} plays from the Plex server {Name}, {Accounts} of its accounts paired: {Candidates} films and episodes, {Items} items found there",
            server.Plays.Count, server.Server.Name, pairs.Count, candidates.Count, items.Count);
        return (candidates, notes);
    }

    /// <param name="unstarredAsHalfStar">Letterboxd only: bring in reviews with no stars at half a star.</param>
    public async Task<ImportReport> Preview(string source, Guid? userId, Stream? file, bool unstarredAsHalfStar = false,
        CancellationToken token = default)
    {
        IReadOnlyList<ImportCandidate> candidates;
        IReadOnlyList<ImportReviewCandidate> reviews = [];
        IReadOnlyList<string> notes;
        if (source == ImportSources.Letterboxd)
        {
            (candidates, reviews, notes) = await LetterboxdAsync(userId, file, unstarredAsHalfStar, token).ConfigureAwait(false);
        }
        else if (source == ImportSources.Plex)
        {
            (candidates, notes) = await PlexAsync(file, token).ConfigureAwait(false);
        }
        else
        {
            (candidates, notes) = Candidates(source, userId, file);
        }

        return await _companion.Recording.Preview(new ImportPreviewRequest(DateTimeOffset.UtcNow)
        {
            Source = source,
            UserId = ImportSources.IsServerWide(source) ? null : userId,
            UserName = userId is { } id && !ImportSources.IsServerWide(source) ? Host.Person(id)?.Name : null,
            Candidates = candidates,
            Reviews = reviews,
            Notes = notes,
        }).ConfigureAwait(false);
    }

    public Task<ImportReport> Commit(Guid importId) =>
        _companion.Recording.Commit(new ImportCommitRequest(DateTimeOffset.UtcNow, importId));

    public Task<ImportUndone> Undo(Guid importId) =>
        _companion.Recording.Undo(new ImportUndoRequest(DateTimeOffset.UtcNow, importId));

    // — The baseline, on its own (§8.2) —

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _baselines = Task.Run(() => TakeBaselinesAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_baselines is not null)
        {
            await Task.WhenAny(_baselines, Task.Delay(TimeSpan.FromSeconds(10), cancellationToken)).ConfigureAwait(false);
        }
    }

    public void Dispose() => _stopping.Dispose();

    private async Task TakeBaselinesAsync(CancellationToken stopping)
    {
        try
        {
            // Let the server finish starting — and its library settle — first.
            await Task.Delay(TimeSpan.FromSeconds(30), stopping).ConfigureAwait(false);
            while (!stopping.IsCancellationRequested)
            {
                await TakeMissingBaselines(stopping).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromHours(6), stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>For each recorded person without a baseline, takes one. Each person once; nothing to import is still a baseline taken.</summary>
    public async Task TakeMissingBaselines(CancellationToken stopping)
    {
        if (!_companion.Recording.IsRecording)
        {
            return;
        }

        var scope = JellyfinHost.Scope(CompanionService.Settings);
        foreach (var person in Host.Everyone().Where(p => scope.Records(p.Id)))
        {
            if (stopping.IsCancellationRequested || _companion.Queries.HasCommittedImport(ImportSources.Jellyfin, person.Id))
            {
                continue;
            }

            try
            {
                var preview = await Preview(ImportSources.Jellyfin, person.Id, null).ConfigureAwait(false);
                var report = await Commit(preview.ImportId).ConfigureAwait(false);
                _logger.LogInformation(
                    "JellyMold Companion took {Name}'s baseline from Jellyfin's watch state: {New} added, {Unchanged} already recorded",
                    person.Name, report.New, report.AlreadyImported + report.Duplicates + report.AfterCutover);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "JellyMold Companion could not take {Name}'s baseline", person.Name);
            }
        }
    }
}
