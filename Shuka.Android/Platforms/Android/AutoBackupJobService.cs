using Android.App;
using Android.App.Job;
using Android.Content;
using Shuka.Android.Services;

namespace Shuka.Android.Platforms.Android;

/// <summary>
/// Background <see cref="JobService"/> that runs scheduled automatic backups even when
/// Shuka is not open. Uses one-shot latency jobs and reschedules after each run so
/// arbitrary hour, day, and calendar-month intervals are respected accurately.
/// </summary>
[Service(
    Permission = "android.permission.BIND_JOB_SERVICE",
    Exported = true)]
public class AutoBackupJobService : JobService
{
    public const int JobId = 41001;
    private const long MinLatencyMs = 60_000L; // 1 minute floor when rescheduling past-due jobs

    private CancellationTokenSource? _cts;

    public override bool OnStartJob(JobParameters? @params)
    {
        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _cts, cts);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            bool needsReschedule = false;
            try
            {
                if (BackupService.IsAutoBackupEnabled)
                {
                    var result = await BackupService.RunIfDueAsync(
                        useLiveSnapshots: false, ct: token);
                    if (result != null && !result.Succeeded)
                        needsReschedule = true;
                }
            }
            catch (OperationCanceledException)
            {
                needsReschedule = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AutoBackupJobService] Error: {ex.Message}");
                needsReschedule = true;
            }
            finally
            {
                // Always keep the next job armed when auto-backup is still enabled.
                if (BackupService.IsAutoBackupEnabled)
                    SyncSchedule();

                if (Interlocked.CompareExchange(ref _cts, null, cts) == cts)
                {
                    try { cts.Dispose(); } catch { }
                }

                JobFinished(@params, needsReschedule);
            }
        }, token);

        return true; // work is running asynchronously
    }

    public override bool OnStopJob(JobParameters? @params)
    {
        var prev = Interlocked.Exchange(ref _cts, null);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        return true; // retry when conditions allow
    }

    /// <summary>
    /// Schedules or cancels the background backup job according to <see cref="BackupService"/> preferences.
    /// </summary>
    public static void SyncSchedule()
    {
        try
        {
            var ctx = global::Android.App.Application.Context;
            var scheduler = (JobScheduler?)ctx.GetSystemService(JobSchedulerService);
            if (scheduler == null) return;

            if (!BackupService.IsAutoBackupEnabled)
            {
                scheduler.Cancel(JobId);
                System.Diagnostics.Debug.WriteLine("[AutoBackupJobService] Cancelled auto-backup job.");
                return;
            }

            var nowUtc = DateTimeOffset.UtcNow;
            var nextUtc = BackupService.NextBackupUtc ?? nowUtc;
            long delayMs = (long)(nextUtc - nowUtc).TotalMilliseconds;
            if (delayMs < MinLatencyMs)
                delayMs = MinLatencyMs;

            // Allow a small flex window so Android can batch wakeups cleanly without losing accuracy.
            long flexMs = Math.Clamp(delayMs / 10, 5 * 60_000L, 60 * 60_000L);
            long deadlineMs = delayMs + flexMs;

            var component = new ComponentName(ctx, Java.Lang.Class.FromType(typeof(AutoBackupJobService)));
            var builder = new JobInfo.Builder(JobId, component)
                .SetMinimumLatency(delayMs)!
                .SetOverrideDeadline(deadlineMs)!
                .SetPersisted(true)!;

            int result = scheduler.Schedule(builder.Build()!);
            if (result != JobScheduler.ResultSuccess)
            {
                // Fallback without SetPersisted in case RECEIVE_BOOT_COMPLETED isn't accepted on a device.
                var fallbackBuilder = new JobInfo.Builder(JobId, component)
                    .SetMinimumLatency(delayMs)!
                    .SetOverrideDeadline(deadlineMs)!;
                result = scheduler.Schedule(fallbackBuilder.Build()!);
            }

            System.Diagnostics.Debug.WriteLine(
                $"[AutoBackupJobService] Scheduled job (result={result}) in {TimeSpan.FromMilliseconds(delayMs):g}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AutoBackupJobService] SyncSchedule failed: {ex.Message}");
        }
    }
}
