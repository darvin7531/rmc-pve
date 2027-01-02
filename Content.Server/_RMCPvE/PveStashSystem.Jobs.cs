using System.IO;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

public sealed partial class PveStashSystem
{
    // Read one directory per dialogue refresh rather than stat every edge in the story.
    internal HashSet<string> JobHistory(Guid owner)
    {
        var path = QuestHistory(owner);
        return Files.IsDir(path) ? new HashSet<string>(Files.DirectoryEntries(path)) : new();
    }

    private static ResPath AcceptedJob(Guid owner, string id) => QuestHistory(owner) / $"{id}.txt";

    internal bool Accepted(Guid owner, string id) => Files.Exists(AcceptedJob(owner, id));

    internal void AcceptJob(Guid owner, string id)
    {
        Files.CreateDir(QuestHistory(owner));
        using var marker = Files.Open(AcceptedJob(owner, id), FileMode.CreateNew);
    }

    internal void CompleteJob(Guid owner, string id) =>
        Files.Rename(AcceptedJob(owner, id), QuestHistory(owner) / $"{id}.dat");
}
