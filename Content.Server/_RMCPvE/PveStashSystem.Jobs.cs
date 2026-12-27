using System.IO;
using Robust.Shared.Utility;

namespace Content.Server._RMCPvE;

public sealed partial class PveStashSystem
{
    // Job IDs come from the server's ordered story, never from a BUI path.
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
