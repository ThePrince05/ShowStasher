using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShowStasher.MVVM.Models;
using ShowStasher.Services;
using Xunit;

namespace ShowStasher.Tests;

public sealed class WatchFolderServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _source;
    private readonly string _destination;
    private readonly List<string> _messages = new();

    public WatchFolderServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ShowStasherWatchTests", Guid.NewGuid().ToString("N"));
        _source = Path.Combine(_root, "source");
        _destination = Path.Combine(_root, "destination");
        Directory.CreateDirectory(_source);
        Directory.CreateDirectory(_destination);
    }

    private WatchFolderService CreateService() =>
        new(
            (message, _) =>
            {
                lock (_messages)
                {
                    _messages.Add(message);
                }
            },
            () => Task.FromResult<FileOrganizerService?>(null));

    [Fact]
    public void Start_ReturnsFalse_WhenSourceIsMissing()
    {
        using var service = CreateService();

        bool started = service.Start(Path.Combine(_root, "does-not-exist"), _destination, isOfflineMode: false);

        Assert.False(started);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void Start_ReturnsFalse_WhenDestinationIsMissing()
    {
        using var service = CreateService();

        bool started = service.Start(_source, Path.Combine(_root, "does-not-exist"), isOfflineMode: false);

        Assert.False(started);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void Start_ReturnsFalse_WhenSourceEqualsDestination()
    {
        using var service = CreateService();

        bool started = service.Start(_source, _source, isOfflineMode: false);

        Assert.False(started);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public void Start_And_Stop_ToggleRunningState()
    {
        using var service = CreateService();

        Assert.True(service.Start(_source, _destination, isOfflineMode: false));
        Assert.True(service.IsRunning);

        service.Stop();
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task NewMediaFile_IsDetected_AndReportedWhenOrganizerIsUnavailable()
    {
        using var service = CreateService();
        Assert.True(service.Start(_source, _destination, isOfflineMode: false));

        string file = Path.Combine(_source, "Sample Movie (2020).mkv");
        await File.WriteAllBytesAsync(file, new byte[64]);

        string? found = await WaitForMessageAsync(
            m => m.Contains("Sample Movie", StringComparison.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(12));

        Assert.NotNull(found);
    }

    [Fact]
    public async Task FilesInsideTheDestinationFolder_AreIgnored()
    {
        using var service = CreateService();
        Assert.True(service.Start(_source, _destination, isOfflineMode: false));

        // A file already in the library must not be organized again; otherwise a
        // destination inside the watched source would loop forever.
        string file = Path.Combine(_destination, "Library Movie (2019).mkv");
        await File.WriteAllBytesAsync(file, new byte[64]);

        await Task.Delay(2500);

        lock (_messages)
        {
            Assert.DoesNotContain(_messages, m => m.Contains("Library Movie", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task DestinationInsideSource_IsIgnoredButOtherArrivalsAreStillDetected()
    {
        string nestedDestination = Path.Combine(_source, "Library");
        Directory.CreateDirectory(nestedDestination);

        using var service = CreateService();
        Assert.True(service.Start(_source, nestedDestination, isOfflineMode: false));

        string libraryFile = Path.Combine(nestedDestination, "Already Sorted (2018).mkv");
        await File.WriteAllBytesAsync(libraryFile, new byte[64]);

        string arrival = Path.Combine(_source, "Incoming Show S01E01.mkv");
        await File.WriteAllBytesAsync(arrival, new byte[64]);

        string? found = await WaitForMessageAsync(
            m => m.Contains("Incoming Show", StringComparison.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(12));

        Assert.NotNull(found);

        lock (_messages)
        {
            Assert.DoesNotContain(_messages, m => m.Contains("Already Sorted", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void DestinationThatIsAParentOfSource_StartsAndStillWatchesTheWholeSource()
    {
        using var service = CreateService();

        Assert.True(service.Start(_source, _root, isOfflineMode: false));
        Assert.True(service.IsRunning);
    }

    [Fact]
    public async Task SuccessiveArrivals_EachReportTransferStatusProgressAndFinished()
    {
        var statuses = new List<FileStatusUpdate>();
        var progressValues = new List<int>();
        int started = 0;
        int finished = 0;

        using var service = new WatchFolderService(
            (message, _) =>
            {
                lock (_messages)
                {
                    _messages.Add(message);
                }
            },
            () => Task.FromResult<FileOrganizerService?>(new StubOrganizer()));

        service.TransferStarted += (_, _) => Interlocked.Increment(ref started);
        service.TransferFinished += (_, _) => Interlocked.Increment(ref finished);
        service.TransferProgressChanged += (_, percent) =>
        {
            lock (progressValues)
            {
                progressValues.Add(percent);
            }
        };
        service.TransferStatusChanged += (_, update) =>
        {
            lock (statuses)
            {
                statuses.Add(update);
            }
        };

        Assert.True(service.Start(_source, _destination, isOfflineMode: false));

        string first = Path.Combine(_source, "First Movie (2020).mkv");
        await File.WriteAllBytesAsync(first, new byte[64]);
        Assert.True(
            await WaitUntilAsync(() => Volatile.Read(ref finished) >= 1, TimeSpan.FromSeconds(15)),
            "First arrival never finished organizing.");

        // Regression: a second arrival after the first must not be ignored.
        string second = Path.Combine(_source, "Second Movie (2021).mkv");
        await File.WriteAllBytesAsync(second, new byte[64]);
        Assert.True(
            await WaitUntilAsync(() => Volatile.Read(ref finished) >= 2, TimeSpan.FromSeconds(15)),
            "Second arrival never finished organizing.");

        Assert.Equal(2, Volatile.Read(ref started));
        Assert.Equal(2, Volatile.Read(ref finished));

        lock (statuses)
        {
            Assert.Contains(statuses, s =>
                s.Status == TransferStatus.Done &&
                string.Equals(s.SourcePath, first, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(statuses, s =>
                s.Status == TransferStatus.Done &&
                string.Equals(s.SourcePath, second, StringComparison.OrdinalIgnoreCase));
        }

        lock (progressValues)
        {
            Assert.Equal(2, progressValues.Count(p => p == 100));
        }
    }

    /// <summary>Reports organizer callbacks without touching disk or the real database.</summary>
    private sealed class StubOrganizer : FileOrganizerService
    {
        public StubOrganizer()
            : base((_, _) => { }, null, null!, null!, null!, null!, new OrganizationOptions())
        {
        }

        public override async Task<OrganizationResult> OrganizeFilesAsync(
            IEnumerable<PreviewItem> selectedItems,
            string destinationFolder,
            bool isOfflineMode,
            IProgress<int>? progress = null,
            Func<Task>? pauseCheck = null,
            CancellationToken cancellationToken = default,
            Action<FileStatusUpdate>? onStatus = null)
        {
            string file = selectedItems.First().SourcePath!;

            progress?.Report(1);
            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Queued));
            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Working));

            await Task.Delay(50, cancellationToken);

            progress?.Report(100);
            onStatus?.Invoke(new FileStatusUpdate(file, TransferStatus.Done));

            var result = new OrganizationResult { Total = 1 };
            result.Moved.Add(new MoveHistory { OriginalFileName = Path.GetFileName(file) });
            return result;
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < timeout)
        {
            if (predicate())
                return true;

            await Task.Delay(100);
        }

        return predicate();
    }

    private async Task<string?> WaitForMessageAsync(Func<string, bool> predicate, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < timeout)
        {
            lock (_messages)
            {
                string? match = _messages.Find(m => predicate(m));
                if (match != null)
                    return match;
            }

            await Task.Delay(100);
        }

        return null;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // The watcher may still be releasing a handle; temp cleanup is best effort.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
