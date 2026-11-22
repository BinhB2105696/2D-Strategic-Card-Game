using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

internal static class SimulationTurnCoach
{
    internal static int Choose(string tracePath, GameState state, int player, IReadOnlyList<GameAction> legal,
        int baseline, int timeoutSeconds, Action heartbeat, out string requestId)
    {
        string directory = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(tracePath)), "coach");
        Directory.CreateDirectory(directory);
        // The coach receives only actor-visible state and the legal candidate order.
        requestId = Guid.NewGuid().ToString("N");
        string request = Path.Combine(directory, requestId + ".request.json");
        string response = Path.Combine(directory, requestId + ".choice");
        SimulationJson.Atomic(request, SimulationJson.Object("id", requestId, "turn", state.TurnNumber,
            "phase", state.CurrentPhase.ToString(), "baselineIndex", baseline,
            "state", SimulationAiContract.Capture(state, player, legal),
            "actionTypes", legal.Select(action => action.Type.ToString()).ToArray()));

        var wait = Stopwatch.StartNew();
        double nextHeartbeat = 0;
        while (wait.Elapsed.TotalSeconds < timeoutSeconds)
        {
            if (File.Exists(response))
            {
                if (!int.TryParse(File.ReadAllText(response).Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
                        out int selected) || selected < 0 || selected >= legal.Count)
                    throw new InvalidDataException("The coach response must select a supplied legal action index.");
                return selected;
            }
            if (wait.Elapsed.TotalSeconds >= nextHeartbeat)
            {
                heartbeat();
                nextHeartbeat = wait.Elapsed.TotalSeconds + 1;
            }
            Thread.Sleep(100);
        }
        File.WriteAllText(Path.Combine(directory, requestId + ".expired"), string.Empty);
        throw new TimeoutException("No coach response for " + requestId + ".");
    }
}
