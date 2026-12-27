using QueryLens.Data.Models;

namespace QueryLens.Data.Diagnostics;

public static class BlockingChain
{
    /// <summary>
    /// Turns flat rows into trees, one per head blocker. Sessions that block each other in a loop
    /// have no head, so one of them starts the tree and each session still appears once.
    /// </summary>
    public static IReadOnlyList<BlockingNode> Build(IEnumerable<BlockingSession> sessions)
    {
        // A session can return more than one row; keep the one that names its blocker.
        var byId = sessions
            .GroupBy(s => s.SessionId)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(s => s.BlockingSessionId is not null) ?? g.First());
        var blockedBy = byId.Values
            .Where(s => s.BlockingSessionId is not null)
            .ToLookup(s => s.BlockingSessionId!.Value);
        var visited = new HashSet<int>();
        var roots = new List<BlockingNode>();

        foreach (var session in byId.Values.OrderBy(s => s.SessionId))
        {
            if (session.BlockingSessionId is not { } blocker || !byId.ContainsKey(blocker))
                roots.Add(BuildNode(session));
        }

        foreach (var session in byId.Values.OrderBy(s => s.SessionId))
        {
            if (!visited.Contains(session.SessionId))
                roots.Add(BuildNode(FindLoopMember(session)));
        }

        return roots;

        BlockingNode BuildNode(BlockingSession session)
        {
            visited.Add(session.SessionId);
            var children = new List<BlockingNode>();

            foreach (var child in blockedBy[session.SessionId].OrderByDescending(s => s.WaitMilliseconds))
            {
                if (!visited.Contains(child.SessionId))
                    children.Add(BuildNode(child));
            }

            return new BlockingNode(session, children);
        }

        // Follows blockers until one repeats, which puts us inside the loop.
        BlockingSession FindLoopMember(BlockingSession session)
        {
            var seen = new HashSet<int>();
            while (seen.Add(session.SessionId))
                session = byId[session.BlockingSessionId!.Value];
            return session;
        }
    }
}
