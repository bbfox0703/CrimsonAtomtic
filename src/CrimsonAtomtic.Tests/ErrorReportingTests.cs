using System.Collections.Concurrent;
using CrimsonAtomtic.Core;
using CrimsonAtomtic.RustInterop;
using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>The error sink and the log are process-wide, so these tests run apart from the rest.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ErrorReportingGroup
{
    public const string Name = "Error reporting";
}

/// <summary>
/// What the user is told about an exception, what only the log gets, and
/// where an exception goes that no caller awaited.
/// </summary>
[Collection(ErrorReportingGroup.Name)]
public sealed class ErrorReportingTests : IDisposable
{
    private sealed class RecordingLog : IAppLog
    {
        public ConcurrentQueue<(string Category, string Message)> Lines { get; } = [];

        public void Write(string category, string message) => Lines.Enqueue((category, message));
    }

    private readonly IAppLog _previousLog = AppLog.Current;
    private readonly Action<Exception>? _previousSink = AppErrors.Sink;
    private readonly RecordingLog _log = new();
    private readonly ConcurrentQueue<Exception> _shown = [];

    public ErrorReportingTests()
    {
        AppLog.Current = _log;
        AppErrors.Sink = _shown.Enqueue;
    }

    public void Dispose()
    {
        AppLog.Current = _previousLog;
        AppErrors.Sink = _previousSink;
    }

    [Fact]
    public void ANativeError_IsASentenceWithTheCodesName_AndItsOwnTextGoesToTheLog()
    {
        const string Native = "crimson_save_write_to_file(C:/x) failed";

        var text = ErrorText.Of(new CrimsonSaveException(CrimsonErrorCode.WriteFailed, Native));

        Assert.EndsWith(" (WRITE_FAILED)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("crimson_save", text, StringComparison.Ordinal);
        Assert.DoesNotContain("C:/x", text, StringComparison.Ordinal);
        Assert.Contains(("errors", Native), _log.Lines);
    }

    [Fact]
    public void AnUnknownCode_KeepsItsNumber()
    {
        var text = ErrorText.Of(new CrimsonSaveException(-12345, "native detail"));

        Assert.EndsWith(" (UNKNOWN(-12345))", text, StringComparison.Ordinal);
        Assert.DoesNotContain("native detail", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFaultNobodyAwaited_IsShownOnceAndLogged()
    {
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AppErrors.Sink = ex =>
        {
            _shown.Enqueue(ex);
            shown.TrySetResult();
        };
        var fault = new InvalidOperationException("late fault");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        FailLater().SafeFireAndForget();
        Assert.Empty(_shown);
        release.SetResult();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Same(fault, Assert.Single(_shown));
        var line = Assert.Single(_log.Lines);
        Assert.Equal("errors", line.Category);
        Assert.Contains("late fault", line.Message, StringComparison.Ordinal);

        async Task FailLater()
        {
            await release.Task;
            throw fault;
        }
    }

    [Fact]
    public void AFaultWithItsOwnHandler_GoesThereOnly()
    {
        var fault = new InvalidOperationException("handled");
        var handled = new List<Exception>();

        // A task that is already complete is observed before the call returns.
        Task.FromException(fault).SafeFireAndForget(handled.Add);

        Assert.Same(fault, Assert.Single(handled));
        Assert.Empty(_shown);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public void ATaskThatSucceeds_ReportsNothing()
    {
        var handled = new List<Exception>();

        Task.CompletedTask.SafeFireAndForget(handled.Add);
        Task.CompletedTask.SafeFireAndForget();

        Assert.Empty(handled);
        Assert.Empty(_shown);
        Assert.Empty(_log.Lines);
    }
}
