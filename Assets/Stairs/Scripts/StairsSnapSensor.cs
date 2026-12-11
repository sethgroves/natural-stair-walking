using System.Collections.Generic;
using UnityEngine;

// Snap sensor: finds sudden jolts in each foot's motion and says which layer of the stair rules caused them.
// A snap is a frame where the ankle's acceleration is above SnapLegs leg lengths per second squared (calibrated
// against the stock walk on flat ground). StairsFootIK splits the ankle's final position into what each of its
// layers contributed; the layer whose own contribution accelerated most that frame is blamed. Each snap is logged
// once when it ends, with its place and time. In the Scene view (and the Game view with Gizmos on) each foot leaves
// a trail: white where it went, grey where the animation alone would have put it, red balls at snaps.
// Press T in Play mode to switch slow motion (one tenth speed) on and off; pause and frame-step with the editor's buttons.
[DefaultExecutionOrder(95)] // after StairsFootIK (50) and StairsFootSensor (90), before StairsRun (100)
public class StairsSnapSensor : MonoBehaviour
{
    // Legs per second squared: the stock walk's own 99.9th percentile on flat ground (240 m/s² on the 0.83 m leg),
    // so a snap is a jolt harsher than anything the walk clip itself does.
    public float SnapLegs = 290f;
    const int Trail = 240;       // frames of trail kept per foot (4 s at 60 fps)

    public class Foot
    {
        public string name; public Transform ankle;
        public readonly Vector3[] p = new Vector3[3]; public readonly Vector3[][] layer = { new Vector3[9], new Vector3[9], new Vector3[9] };
        public int seen; public float accel; // this frame, m/s²
        public float lastDt;
        public bool snapping; public int startFrame; public float startTime, worst; public Vector3 worstPoint; public string worstBlame; public bool worstPlanted;
        public readonly Queue<Vector3> trail = new(), animTrail = new();
        public readonly List<Vector3> snaps = new();
    }

    public Foot[] feet;
    public readonly List<string> events = new();
    public readonly Dictionary<string, int> blameCount = new();
    public float maxAccel; // largest ankle acceleration seen, m/s²
    StairsFootIK ik;
    float leg;
    int frame;

    void Awake()
    {
        var a = GetComponent<Animator>();
        ik = GetComponent<StairsFootIK>();
        feet = new[] { new Foot { name = "left", ankle = a.GetBoneTransform(HumanBodyBones.LeftFoot) },
                       new Foot { name = "right", ankle = a.GetBoneTransform(HumanBodyBones.RightFoot) } };
        var hip = a.GetBoneTransform(HumanBodyBones.LeftUpperLeg); var knee = a.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        leg = Vector3.Distance(hip.position, knee.position) + Vector3.Distance(knee.position, feet[0].ankle.position);
    }

    void Update()
    {
        var kb = UnityEngine.InputSystem.Keyboard.current;
        if (kb != null && kb.tKey.wasPressedThisFrame) Time.timeScale = Time.timeScale < 1f ? 1f : 0.1f;
    }

    void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        for (int i = 0; i < 2; i++)
        {
            var f = feet[i];
            f.p[0] = f.p[1]; f.p[1] = f.p[2]; f.p[2] = f.ankle.position;
            if (ik != null) { (f.layer[0], f.layer[1], f.layer[2]) = (f.layer[1], f.layer[2], f.layer[0]); System.Array.Copy(ik.layers[i], f.layer[2], ik.layers[i].Length); }
            f.seen++;
            if (f.seen < 3) { f.lastDt = dt; }
            f.trail.Enqueue(f.p[2]); f.animTrail.Enqueue(ik != null ? ik.animAnkle[i] : f.p[2]);
            if (f.trail.Count > Trail) { f.trail.Dequeue(); f.animTrail.Dequeue(); }
            if (f.seen < 3) continue;
            // Velocities over each frame's own time, so uneven frame times in hand play don't read as jolts.
            f.accel = ((f.p[2] - f.p[1]) / dt - (f.p[1] - f.p[0]) / f.lastDt).magnitude / ((dt + f.lastDt) / 2f);
            maxAccel = Mathf.Max(maxAccel, f.accel);
            bool snap = f.accel > SnapLegs * leg;
            if (snap && !f.snapping) { f.snapping = true; f.startFrame = frame; f.startTime = Time.time; f.worst = 0f; }
            if (snap && f.accel > f.worst)
            {
                f.worst = f.accel; f.worstPoint = f.p[2]; f.worstPlanted = ik != null && ik.planted[i];
                f.worstBlame = Blame(f, dt);
            }
            if (!snap && f.snapping) End(f);
            f.lastDt = dt;
        }
        frame++;
    }

    // The two layers whose own share of the ankle's position accelerated most this frame, with their sizes.
    string Blame(Foot f, float dt)
    {
        if (ik == null) return "no stair rules running";
        var acc = new (float a, int k)[StairsFootIK.LayerNames.Length];
        for (int k = 0; k < acc.Length; k++) acc[k] = (((f.layer[2][k] - 2f * f.layer[1][k] + f.layer[0][k]) / (dt * dt)).magnitude, k);
        System.Array.Sort(acc, (x, y) => y.a.CompareTo(x.a));
        return System.FormattableString.Invariant($"{StairsFootIK.LayerNames[acc[0].k]} ({acc[0].a:0} m/s²), then {StairsFootIK.LayerNames[acc[1].k]} ({acc[1].a:0} m/s²)");
    }

    void End(Foot f)
    {
        f.snapping = false;
        f.snaps.Add(f.worstPoint);
        string gate = "outside every gate";
        foreach (var g in FindObjectsByType<StairsGate>(FindObjectsInactive.Exclude)) if (g.Contains(transform.position)) { gate = "body in " + g.name; break; }
        string main = f.worstBlame.Split(" (")[0];
        if (gate != "outside every gate") blameCount[main] = blameCount.TryGetValue(main, out int n) ? n + 1 : 1;
        string line = System.FormattableString.Invariant($"snap: {f.name} foot {f.worst:0} m/s² at ({f.worstPoint.x:0.00}, {f.worstPoint.y:0.00}, {f.worstPoint.z:0.00}), frames {f.startFrame}-{frame - 1} (t {f.startTime:0.00} s), foot {(f.worstPlanted ? "planted" : "swinging")}, {gate}; caused by {f.worstBlame}");
        events.Add(line);
        Debug.Log("[Stairs] " + line);
    }

    public void Flush() { foreach (var f in feet) if (f.snapping) End(f); }

    void OnDrawGizmos()
    {
        if (feet == null) return;
        foreach (var f in feet)
        {
            Draw(f.animTrail, new Color(0.5f, 0.5f, 0.5f));
            Draw(f.trail, Color.white);
            Gizmos.color = Color.red;
            foreach (var s in f.snaps) Gizmos.DrawSphere(s, 0.02f);
        }
    }

    static void Draw(Queue<Vector3> q, Color c)
    {
        Gizmos.color = c;
        Vector3? last = null;
        foreach (var p in q) { if (last is Vector3 l) Gizmos.DrawLine(l, p); last = p; }
    }
}
