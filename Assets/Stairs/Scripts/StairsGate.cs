using System.Collections.Generic;
using UnityEngine;

// A box around one straight staircase (plus room to walk up to it). It measures the stairs itself:
// it scans the surface along the box's forward axis, finds every step edge, and works out the rise,
// run, how many steps there are, and which way is up. Characters read these numbers instead of
// assuming a step size. Nothing here is tuned to one staircase.
public class StairsGate : MonoBehaviour
{
    public Vector3 size = new(1.2f, 3f, 4f); // box in local space, centred on the transform

    public float Rise { get; private set; }        // typical step height, m
    public float Run { get; private set; }         // typical step depth, m
    public int StepCount { get; private set; }
    public Vector3 UpDirection { get; private set; } // horizontal direction that climbs the stairs
    readonly List<float> edges = new();            // local z of each step edge, sorted

    const float SampleSpacing = 0.005f, EdgeHeight = 0.01f;

    void Awake() => Measure();

    // Scan the centre line every 5 mm, then pin each edge down to ~0.01 mm by halving the gap between samples.
    public void Measure()
    {
        edges.Clear();
        var rises = new List<float>();
        float rising = 0f, half = size.z / 2f;
        int n = Mathf.CeilToInt(size.z / SampleSpacing);
        float prevZ = -half, prevH = Height(prevZ);
        for (int i = 1; i <= n; i++)
        {
            float z = -half + i * size.z / n, h = Height(z);
            if (!float.IsNaN(h) && !float.IsNaN(prevH) && Mathf.Abs(h - prevH) > EdgeHeight)
            {
                float lo = prevZ, hi = z;
                for (int k = 0; k < 10; k++)
                {
                    float mid = (lo + hi) / 2f;
                    if (Mathf.Abs(Height(mid) - prevH) < EdgeHeight) lo = mid; else hi = mid;
                }
                edges.Add((lo + hi) / 2f);
                rises.Add(Mathf.Abs(h - prevH));
                rising += h - prevH;
            }
            prevZ = z; prevH = h;
        }
        StepCount = edges.Count;
        var runs = new List<float>();
        for (int i = 1; i < edges.Count; i++) runs.Add(edges[i] - edges[i - 1]);
        Rise = Median(rises);
        Run = Median(runs);
        UpDirection = rising >= 0f ? transform.forward : -transform.forward;
    }

    // How far past the sides of the steps a body still counts as on them: a body walking along the edge has its
    // centre past the side while a foot is still on the steps (hand play: 0.61-0.65 m from the middle of 1.2 m wide
    // stairs, so the rules never switched on). Set by StairsFootIK from the character's leg.
    // shortcut: one value for every character in the scene; make it per character if several sizes share stairs.
    public static float SideMargin;

    // Is p inside the box (approach room included, and SideMargin past each side)?
    public bool Contains(Vector3 p)
    {
        Vector3 l = transform.InverseTransformPoint(p);
        return Mathf.Abs(l.x) <= size.x / 2f + SideMargin && Mathf.Abs(l.y) <= size.y / 2f && Mathf.Abs(l.z) <= size.z / 2f;
    }

    // Where the steps start and end (world space), along the line through the gate's centre.
    public Vector3 Bottom => Along(UpDirection == transform.forward ? edges[0] : edges[^1]);
    public Vector3 Top => Along(UpDirection == transform.forward ? edges[^1] + Run : edges[0] - Run);
    Vector3 Along(float z) => transform.TransformPoint(new Vector3(0f, 0f, z));

    // World position of the middle of the step under p, or false if p isn't over a step.
    // Each step runs from one edge to the next; the top step has no edge after it, so it is taken as one Run deep.
    // The ground just before the first step counts as step -1, also one Run deep, so a foot can be placed
    // to set up a clean first step.
    public bool StepCentre(Vector3 p, out Vector3 centre) => StepCentre(p, out centre, out _);

    // Same, plus which step it is (0 = the bottom step, -1 = the ground before it).
    public bool StepCentre(Vector3 p, out Vector3 centre, out int step)
    {
        centre = default; step = -2;
        if (StepCount == 0) return false;
        Vector3 l = transform.InverseTransformPoint(p);
        float sign = Vector3.Dot(UpDirection, transform.forward) > 0f ? 1f : -1f, u = l.z * sign; // u grows uphill
        int n = edges.Count;
        for (int i = -1; i < n; i++)
        {
            // Edges in uphill order: for stairs climbing toward -z the list is reversed.
            float from = i < 0 ? EdgeUp(0, sign, n) - Run : EdgeUp(i, sign, n);
            float to = i + 1 < n ? EdgeUp(i + 1, sign, n) : from + Run;
            if (u >= from && u < to)
            {
                centre = transform.TransformPoint(new Vector3(l.x, l.y, (from + to) / 2f * sign));
                step = i;
                return true;
            }
        }
        return false;
    }

    float EdgeUp(int i, float sign, int n) => sign > 0f ? edges[i] : -edges[n - 1 - i];

    // Surface height at local z on the centre line, or NaN. Layer 1 = Default (the stairs, not characters).
    float Height(float z)
    {
        Vector3 top = transform.TransformPoint(new Vector3(0f, size.y / 2f, z));
        return Physics.Raycast(top, Vector3.down, out var hit, size.y, 1, QueryTriggerInteraction.Ignore) ? hit.point.y : float.NaN;
    }

    static float Median(List<float> v)
    {
        if (v.Count == 0) return 0f;
        v.Sort();
        return v[v.Count / 2];
    }

    void OnDrawGizmos()
    {
        Gizmos.matrix = transform.localToWorldMatrix;
        Gizmos.color = new Color(0.72f, 0.95f, 0.29f);
        Gizmos.DrawWireCube(Vector3.zero, size);
        foreach (float z in edges) Gizmos.DrawLine(new Vector3(-size.x / 2f, 0f, z), new Vector3(size.x / 2f, 0f, z));
    }
}
