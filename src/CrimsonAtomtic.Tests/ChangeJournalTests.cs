using CrimsonAtomtic.Ui.Services;
using Xunit;

namespace CrimsonAtomtic.Tests;

/// <summary>
/// The list of unsaved changes: its order, when it says it changed, and that
/// a write from a worker thread reaches the bound list on the thread the
/// journal was made on.
/// </summary>
public sealed class ChangeJournalTests
{
    /// <summary>Holds posted callbacks until the test runs them, like a busy UI thread.</summary>
    private sealed class QueueingContext : SynchronizationContext
    {
        private readonly Queue<Action> _posted = new();

        public int Pending => _posted.Count;

        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue(() => d(state));

        public void RunPosted() => On(() =>
        {
            while (_posted.TryDequeue(out var next))
            {
                next();
            }
        });

        /// <summary>Run <paramref name="body"/> as code on this context's thread.</summary>
        public void On(Action body)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { body(); }
            finally { SetSynchronizationContext(previous); }
        }
    }

    [Fact]
    public async Task AWriteFromAnotherThread_WaitsForTheJournalsOwn()
    {
        var ui = new QueueingContext();
        ChangeJournal journal = null!;
        ui.On(() => journal = new ChangeJournal());

        await Task.Run(() => journal.Log("Dye", "from a worker"), TestContext.Current.CancellationToken);
        Assert.Empty(journal.Entries);
        Assert.Equal(1, ui.Pending);
        ui.RunPosted();
        Assert.Equal("from a worker", Assert.Single(journal.Entries).Summary);

        await Task.Run(journal.Clear, TestContext.Current.CancellationToken);
        Assert.Single(journal.Entries);
        ui.RunPosted();
        Assert.Empty(journal.Entries);
    }

    [Fact]
    public void AWriteOnTheJournalsOwnThread_IsThereAtOnce()
    {
        var ui = new QueueingContext();
        ui.On(() =>
        {
            var journal = new ChangeJournal();
            journal.Log("Dye", "one");
            Assert.Single(journal.Entries);
        });
        Assert.Equal(0, ui.Pending);
    }

    [Fact]
    public void EntriesKeepTheirOrder_AndEachChangeIsAnnouncedOnce()
    {
        var journal = new ChangeJournal();
        var counts = new List<int>();
        journal.Changed += (_, _) => counts.Add(journal.Count);

        journal.Log("Dye", "one");
        journal.Log("Sockets", "two", "more");
        Assert.Equal([("Dye", "one", null), ("Sockets", "two", "more")],
            journal.Entries.Select(e => (e.Category, e.Summary, e.Details)));
        Assert.True(journal.HasUnsavedChanges);
        journal.Clear();
        Assert.False(journal.HasUnsavedChanges);

        // Clearing what is empty already changes nothing.
        journal.Clear();
        Assert.Equal([1, 2, 0], counts);
    }

    [Theory]
    [InlineData("", "summary")]
    [InlineData("Dye", "")]
    public void AnEntryWithoutTextIsRefused(string category, string summary)
    {
        var journal = new ChangeJournal();

        Assert.Throws<ArgumentException>(() => journal.Log(category, summary));

        Assert.Empty(journal.Entries);
    }
}
