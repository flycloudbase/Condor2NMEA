namespace Condor2Nmea.Core.Setup;

/// <summary>Which of the five setup steps are done, and where the assistant continues.</summary>
public sealed record SetupProgress(bool Driver, bool Port, bool CondorOutputs, bool CondorData, bool Device)
{
    public const int StepCount = 5;

    /// <summary>X-Plane sends its data over the network: driver, COM port and Condor's outputs (steps 1–3) do not exist.</summary>
    public const int FirstXPlaneStep = 4;

    public static SetupProgress ForXPlane(bool data, bool device) => new(true, true, true, data, device);

    public bool IsDone(int step) => step switch
    {
        1 => Driver,
        2 => Port,
        3 => CondorOutputs,
        4 => CondorData,
        5 => Device,
        _ => false,
    };

    /// <summary>First step that is not done; the last step when everything is done.</summary>
    public int FirstOpenStep()
    {
        for (var i = 1; i <= StepCount; i++)
            if (!IsDone(i))
                return i;
        return StepCount;
    }

    /// <summary>The next open step after <paramref name="current"/>, or the step after it when all later steps are done.</summary>
    public int NextStep(int current)
    {
        for (var i = current + 1; i <= StepCount; i++)
            if (!IsDone(i))
                return i;
        return Math.Min(current + 1, StepCount);
    }

    /// <summary>
    /// The program can start on the overview: driver, port and Condor outputs are set up and a flight computer was
    /// connected at least once. Steps 4 and 5 only turn green while Condor flies, so they are not required right now.
    /// </summary>
    public static bool IsComplete(bool driver, bool port, bool condorOutputs, bool deviceEverConnected) =>
        driver && port && condorOutputs && deviceEverConnected;
}

/// <summary>Small German status texts shared by the overview and the notification area.</summary>
public static class StatusTexts
{
    /// <summary>"seit 45 s", "seit 3 min", "seit 2 h".</summary>
    public static string Since(TimeSpan span) =>
        span.TotalSeconds < 90 ? $"seit {Math.Max(0, (int)span.TotalSeconds)} s"
        : span.TotalMinutes < 90 ? $"seit {(int)span.TotalMinutes} min"
        : $"seit {(int)span.TotalHours} h";
}
