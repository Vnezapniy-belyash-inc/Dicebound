using UnityEngine;

internal static class DiceMotion
{
    internal const float Height = 1.575f;
    internal const float MaxHorizontalSpeed = 12.5f;
    internal const float MaxLiftSpeed = 2.5f;
    private static PhysicsMaterial _surface;

    internal static void Configure(MeshCollider collider)
    {
        if (!_surface)
            _surface = new PhysicsMaterial("Dice resin")
            {
                bounciness = .22f,
                bounceCombine = PhysicsMaterialCombine.Maximum
            };
        collider.sharedMaterial = _surface;
    }

    internal static void ConfigureSleep(Rigidbody body, DieType type)
    {
        if (type is DieType.d10 or DieType.d100) body.sleepThreshold = .00015f;
        if (type == DieType.d20)
        {
            // Resolve the small alternating face contacts without repeatedly kicking the die off the table.
            body.solverIterations = 12;
            body.solverVelocityIterations = 6;
            body.maxDepenetrationVelocity = .4f;
        }
    }

    internal static bool ReadyToRead(DieType type, DieFaceData[] faces, Quaternion rotation, float quiet)
    {
        if (quiet < .26f) return false;
        // A trapezohedron can pause on an edge. Allow time to tip, but bound the
        // wait when another die is physically supporting it at an angle.
        if (type is not (DieType.d10 or DieType.d100) || quiet >= 1.2f) return true;
        foreach (var face in faces)
            if ((rotation * face.normal).y > .985f) return true;
        return false;
    }

    internal static void Gravity(Rigidbody body, DieType type)
    {
        if (!body || body.isKinematic || body.IsSleeping()) return;

        if (type == DieType.d20)
        {
            // Resist rolling on the table and let normal gravity handle the last contacts.
            bool nearTable = body.position.y <= .68f;
            if (nearTable) return;
        }

        // Near rest, extra downward force can keep tightly packed hulls jittering.
        // Leave the final contact and sleep transition to normal world gravity.
        if (body.position.y > .6f || body.linearVelocity.sqrMagnitude > .36f)
            body.AddForce(Vector3.down * 15f, ForceMode.Acceleration);
    }

    internal static Vector3 Spin(Vector3 speed, float energy)
    {
        var axis = Vector3.Cross(Vector3.up, speed).normalized;
        return (axis + Random.onUnitSphere * .72f).normalized * Mathf.Lerp(3, 28, energy);
    }

    internal static Vector3 Offset(int index, int count, float angle)
    {
        if (count < 2) return Vector3.zero;
        int width = Mathf.CeilToInt(Mathf.Sqrt(count));
        int row = index / width;
        int columns = Mathf.Min(width, count - row * width);
        var spacing = new Vector3(index % width - (columns - 1) * .5f,
            0, row - ((count - 1) / width) * .5f);
        // Neighbours breathe apart independently without crossing their collision radii.
        float phase = angle * Mathf.Deg2Rad * 4 + index * 2.4f;
        spacing += new Vector3(Mathf.Cos(phase), 0, Mathf.Sin(phase)) * .055f;
        return Quaternion.Euler(0, angle, 0) * spacing * 1.14f;
    }
}

internal sealed class DiceGesture
{
    private Vector3 _speed;
    internal float Shake { get; private set; }
    internal float Angle { get; private set; }

    internal void Reset()
    {
        _speed = Vector3.zero;
        Shake = Angle = 0;
    }

    internal void Sample(Vector3 displacement, float dt)
    {
        if (dt <= 0) return;
        displacement.y = 0;
        var speed = Vector3.ClampMagnitude(displacement / dt, 32);
        float reversal = Mathf.Max(0, -Vector3.Dot(speed.normalized, _speed.normalized));
        Shake = Mathf.Clamp01(Shake - dt * 1.8f + reversal * Mathf.Min(speed.magnitude, _speed.magnitude) * .055f);
        Angle += Shake * dt * 230;
        _speed = Vector3.Lerp(_speed, speed, 1 - Mathf.Exp(-dt / .055f));
    }

    internal Vector3 Release(out float energy)
    {
        float strength = 1 - Mathf.Exp(-_speed.magnitude / 8);
        energy = Mathf.Clamp01(strength + Shake * .55f);
        // Preserve the short toss. Only fast gestures use the extra range.
        float boost = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.5f, .95f, strength));
        float speed = strength * Mathf.Lerp(10f, DiceMotion.MaxHorizontalSpeed, boost);
        return _speed.normalized * speed + Vector3.up * (strength * DiceMotion.MaxLiftSpeed);
    }
}
