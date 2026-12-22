using RadioEncoder.Core.Journal;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class JournalTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 12, 0, 0, TimeSpan.FromHours(1));
    private static readonly DateOnly Day = new(2026, 3, 10);

    private readonly string _directory = Directory.CreateTempSubdirectory("journal-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static JournalEntry Entry(int minute, JournalCategory category = JournalCategory.Stream) =>
        new(Noon.AddMinutes(minute), category, "Zoé", $"événement {minute}\nsuite");

    [Fact]
    public void Read_ReturnsLatestFirst_FilteredAndLimited()
    {
        var store = new JournalStore(_directory, 90);
        for (var i = 0; i < 5; i++)
        {
            store.Append(Entry(i));
        }

        store.Append(Entry(5, JournalCategory.Audio));

        Assert.Equal([Entry(5, JournalCategory.Audio), Entry(4)], store.Read(Day, null, 2));
        Assert.Equal([Entry(4), Entry(3), Entry(2)], store.Read(Day, JournalCategory.Stream, 3));
        Assert.Empty(store.Read(Day.AddDays(1), null, 10));
    }

    [Fact]
    public void TruncatedLine_DoesNotHideOthers()
    {
        var store = new JournalStore(_directory, 90);
        store.Append(Entry(1));
        File.AppendAllText(Directory.GetFiles(_directory).Single(), "{\"Time\":\"2026-\n");
        store.Append(Entry(2));
        Assert.Equal([Entry(2), Entry(1)], store.Read(Day, null, 10));
    }

    [Fact]
    public void Append_KeepsRetentionDays_AndForeignFiles()
    {
        foreach (var name in (string[])["2025-12-10.jsonl", "2025-12-11.jsonl", "notes.jsonl", "2020-01-01.txt"])
        {
            File.WriteAllText(Path.Combine(_directory, name), "");
        }

        new JournalStore(_directory, 90).Append(Entry(0));

        Assert.Equal(
            ["2020-01-01.txt", "2025-12-11.jsonl", "2026-03-10.jsonl", "notes.jsonl"],
            Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }
}
