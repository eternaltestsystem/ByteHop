using System;
using System.IO;
using ByteHop.Core.Files;
using ByteHop.Core.Sessions;
using Xunit;

namespace ByteHop.Core.Tests.Sessions;

public sealed class TransferJournalTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly ManualTime _time = new();

    public void Dispose() => _folder.Dispose();

    private TransferJournal NewJournal() => new(_folder.Combine("data", "transfers.json"), _time);

    private PendingTransfer Pending(string id, string partialPath) =>
        new(id, "phone", "RedOwlLake", TransferDirection.Pull, "s1", "", _folder.Combine("Ziel"), ["a.bin"], [], 1,
            _time.GetUtcNow(), _time.GetUtcNow())
        {
            Partial = new PendingFile("a.bin", partialPath, 100, _time.GetUtcNow()),
        };

    [Fact]
    public void Pending_transfers_survive_a_restart()
    {
        var partial = _folder.CreateFile("Ziel/a.bin" + LocalFileSystem.PartialSuffix, "12345");
        NewJournal().Save(Pending("t1", partial));

        var loaded = Assert.Single(NewJournal().PendingWith("phone"));

        Assert.Equal(("t1", "a.bin", partial), (loaded.Id, loaded.Remaining[0], loaded.Partial!.PartialPath));
        Assert.Empty(NewJournal().PendingWith("pc"));
    }

    [Fact]
    public void An_unfinished_upload_is_found_only_for_the_same_file_from_the_same_device()
    {
        var target = _folder.Combine("Eingang", "film.mp4");
        _folder.CreateFile("Eingang/film.mp4" + LocalFileSystem.PartialSuffix, "1234567890");
        var modified = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var journal = NewJournal();

        journal.AddIncoming(new IncomingPartial("pc", target, 100, modified, _time.GetUtcNow()));
        Assert.Equal(0, journal.TakeIncoming("laptop", target, 100, modified)); // another device: forgotten

        journal.AddIncoming(new IncomingPartial("pc", target, 100, modified, _time.GetUtcNow()));
        Assert.Equal(0, journal.TakeIncoming("pc", target, 100, modified.AddSeconds(1))); // changed source

        journal.AddIncoming(new IncomingPartial("pc", target, 100, modified, _time.GetUtcNow()));
        Assert.Equal(10, NewJournal().TakeIncoming("pc", target, 100, modified)); // also after a restart
        Assert.Equal(0, NewJournal().TakeIncoming("pc", target, 100, modified)); // taken once
    }

    [Fact]
    public void After_seven_days_entries_and_partial_files_go()
    {
        var pulled = _folder.CreateFile("Ziel/a.bin" + LocalFileSystem.PartialSuffix, "123");
        var uploaded = _folder.CreateFile("Eingang/b.bin" + LocalFileSystem.PartialSuffix, "456");
        var journal = NewJournal();
        journal.Save(Pending("t1", pulled));
        journal.AddIncoming(new IncomingPartial("pc", _folder.Combine("Eingang", "b.bin"), 10, _time.GetUtcNow(), _time.GetUtcNow()));

        _time.Advance(TimeSpan.FromDays(6));
        Assert.Equal(0, journal.Purge());

        _time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(2, journal.Purge());
        Assert.Empty(NewJournal().PendingWith("phone"));
        Assert.False(File.Exists(pulled));
        Assert.False(File.Exists(uploaded));
    }
}
