using UnityEngine;

// One immutable path per input lock. Its clock is simulation time, not the
// number of pressure samples or the number of rendered frames.
internal readonly struct RocketFlightPlan
{
    private readonly float start, goal, entry, cruise, exit, blend;
    internal float Duration { get; }

    internal RocketFlightPlan(float startHeight, float goalHeight, float entrySpeed,
        float exitSpeed, float maxSpeed, float requestedSeconds, float blendSeconds)
    {
        start = startHeight;
        goal = goalHeight;
        entry = Mathf.Clamp(entrySpeed, 0f, maxSpeed);
        exit = Mathf.Clamp(exitSpeed, 0f, maxSpeed);
        float distance = Mathf.Max(0f, goal - start);

        // Avoid a timed hold for a tiny residual distance. A zero-length path
        // starts drifting immediately, even if the rocket never picked up speed.
        float desired = Mathf.Min(requestedSeconds, distance / (0.1f * maxSpeed));
        float edgeAverage = (entry + exit) * 0.5f;
        // Shorten both blends if they would overlap or consume the whole path.
        blend = Mathf.Min(blendSeconds, 0.5f * desired);
        if (edgeAverage > 0f) blend = Mathf.Min(blend, 0.5f * distance / edgeAverage);

        // Integral of both smooth transitions plus the constant-speed middle:
        // distance = blend * edgeAverage + (Duration - blend) * cruise.
        // Extend the plan only as needed to respect the speed ceiling.
        float middleDistance = distance - blend * edgeAverage;
        float duration = Mathf.Max(desired, blend + middleDistance / maxSpeed);
        cruise = duration > blend ? Mathf.Min(maxSpeed, middleDistance / (duration - blend)) : 0f;
        Duration = duration;
    }

    internal float HeightAt(float seconds, out float speed)
    {
        if (seconds >= Duration)
        {
            speed = exit;
            return goal + exit * (seconds - Duration);
        }
        if (seconds < blend)
            return start + RampDistance(seconds, entry, out speed);

        float remaining = Duration - seconds;
        if (remaining < blend)
            return goal - RampDistance(remaining, exit, out speed);

        speed = cruise;
        return start + 0.5f * (entry + cruise) * blend + (seconds - blend) * cruise;
    }

    // Integrate cubic smoothstep exactly. Evaluating the last ramp backwards
    // from goal makes the post-score drift continuous across a physics tick.
    private float RampDistance(float seconds, float edgeSpeed, out float speed)
    {
        float u = seconds / blend;
        float change = (cruise - edgeSpeed) * u * u;
        speed = edgeSpeed + change * (3f - 2f * u);
        return seconds * (edgeSpeed + change * (1f - 0.5f * u));
    }
}
