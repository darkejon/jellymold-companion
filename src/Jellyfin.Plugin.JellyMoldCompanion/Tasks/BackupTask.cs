using JellyMoldCompanion.Recording;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Tasks;

/// <summary>
/// Nightly, under Dashboard → Scheduled Tasks (design §10.3): a consistent copy of the history, the old copies
/// pruned to seven daily and four weekly, and progress samples past their retention dropped. When the admin has chosen
/// it, deleted accounts' history is removed too (design §19, decision 5).
/// </summary>
public sealed class BackupTask : IScheduledTask
{
    private readonly CompanionService _companion;
    private readonly ILogger<BackupTask> _logger;

    public BackupTask(CompanionService companion, ILogger<BackupTask> logger)
    {
        _companion = companion;
        _logger = logger;
    }

    public string Name => "Back up watch history";

    public string Key => "JellyMoldCompanionBackup";

    public string Description => "Copies JellyMold Companion's history database, keeps a week of daily copies and a month of weekly ones, drops progress samples past their retention, and clears previews of imports nobody went ahead with. When chosen in the settings, it also removes what is kept for deleted accounts.";

    public string Category => "JellyMold Companion";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var settings = CompanionService.Settings;
        var database = _companion.Database;
        if (database.IsReadOnly || _companion.StartupError is not null)
        {
            _logger.LogWarning("JellyMold Companion's history is not open for writing; nothing backed up");
            return Task.CompletedTask;
        }

        database.Backup();
        progress.Report(60);
        database.PruneBackups(Math.Max(1, settings.DailyBackupsToKeep), Math.Max(0, settings.WeeklyBackupsToKeep));
        progress.Report(80);

        var now = DateTimeOffset.UtcNow;
        if (settings.SampleRetentionDays > 0)
        {
            _companion.Enqueue(new TrimSamples(now, now.AddDays(-settings.SampleRetentionDays)));
        }

        // A preview nobody imported within a day is not kept: it is a note of what an import would add, not history.
        _companion.Enqueue(new ClearPreviews(now, now.AddDays(-1)));

        if (settings.RemoveDeletedAccounts)
        {
            NoteAccountsJellyfinNoLongerHas(now);
            _companion.Enqueue(new RemoveDeletedAccounts(now));
        }

        progress.Report(100);
        return Task.CompletedTask;
    }

    /// <summary>
    /// An account deleted while the plugin was not listening (Jellyfin restarting, the plugin updating) is found here:
    /// anyone recorded whom Jellyfin no longer has is treated as deleted, as the event would have been. Never when
    /// Jellyfin lists nobody, which would mean its list could not be read, not that everyone has gone.
    /// </summary>
    private void NoteAccountsJellyfinNoLongerHas(DateTimeOffset now)
    {
        var current = _companion.Host.Everyone().Select(person => person.Id).ToHashSet();
        if (current.Count == 0)
        {
            return;
        }

        foreach (var person in _companion.Queries.Users().Where(p => p.DeletedAt is null && !current.Contains(p.UserId)))
        {
            _logger.LogInformation("JellyMold Companion has history for {UserId}, which Jellyfin no longer has; treating the account as deleted", person.UserId);
            _companion.Enqueue(new JellyfinUserDeleted(now, person.UserId));
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
#if JELLYFIN_12
            Type = TaskTriggerInfoType.DailyTrigger,
#else
            Type = TaskTriggerInfo.TriggerDaily,
#endif
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks,
        },
    ];
}
