using System.Collections.Generic;
using UnityEngine;

// Leg sensor: watches the whole leg, not just the ankle. The snap sensor only sees where the foot goes; a leg can put
// its foot exactly right while the thigh and shin whip around or the knee swings sideways, which is what "legs swinging
// wildly" looks like. Every frame, for each leg:
//  - how hard the thigh and the shin are being turned (angular acceleration, degrees per second squared), measured in
//    the character's own frame so the body turning doesn't count; the same for the pose the animation alone gives;
//  - which way each knee points: the angle around the hip-to-ankle line between the knee and the character's forward
//    (0 = straight ahead, 180 = backwards), for the final pose and for the animation alone (each around its own line);
//    an IK knee that flips or wobbles shows up here. Undefined (NaN) when that leg is too straight to have a direction;
//  - how straight the leg is (hip-to-ankle distance over the leg's length) and whether the IK was asked to reach
//    further than the leg can (a straight leg has no well-defined knee direction).
// A "leg whip" is a frame where the thigh or shin turns harder than SwingLimit (calibrated on the stock walk).
// Each is logged once when it ends, with what the animation alone was doing in that frame, so it is clear whether
// the stair rules or the animation caused it. Knee trails are drawn in the Scene view: cyan where the knee went,
// dark blue where the animation alone put it, magenta balls at leg whips.
[DefaultExecutionOrder(92)] // after StairsFootIK (50) and StairsFootSensor (90), before StairsRun (100)
public class StairsLegSensor : MonoBehaviour
{
    // Degrees per second squared: the stock walk's own 99.9th percentile (thigh and shin, flat ground), so a whip is
    // a turn harsher than anything the walk clip does by itself.
    public float SwingLimit = 45000f;
    const int Trail = 240;

    public class Leg
    {
        public string name; public Transform up, low, foot;
        public Vector3 thighDir, shinDir, aThighDir, aShinDir;       // last frame's bone directions, character frame
        public Vector3 thighW, shinW, aThighW, aShinW;               // last frame's angular velocities (rad/s)
        public int seen;
        // This frame (public for StairsRun's CSV):
        public float thighAcc, shinAcc, animThighAcc, animShinAcc;   // deg/s²
        public float kneeDir, animKneeDir, straight; public bool atLimit;
        public bool whipping; public int startFrame; public float startTime, worst; public string worstText; public Vector3 worstPoint;
        public readonly Queue<Vector3> trail = new(), animTrail = new();
        public readonly List<Vector3> whips = new();
    }

    public Leg[] legs;
    public readonly List<string> events = new();
    public float maxAcc;
    StairsFootIK ik;
    StairsGate[] gates;
    float legLen;
    int frame;

    void Awake()
    {
        var a = GetComponent<Animator>();
        ik = GetComponent<StairsFootIK>();
        legs = new[] { Make(a, "left", true), Make(a, "right", false) };
        legLen = Vector3.Distance(legs[0].up.position, legs[0].low.position) + Vector3.Distance(legs[0].low.position, legs[0].foot.position);
        gates = FindObjectsByType<StairsGate>(FindObjectsInactive.Exclude);
    }

    static Leg Make(Animator a, string name, bool left) => new Leg
    {
        name = name,
        up = a.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg),
        low = a.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg),
        foot = a.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot),
    };

    void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        for (int i = 0; i < 2; i++)
        {
            var l = legs[i];
            Vector3 hip = l.up.position, knee = l.low.position, ankle = l.foot.position;
            Vector3 aHip = ik != null ? ik.animHip[i] : hip, aKnee = ik != null ? ik.animKnee[i] : knee, aAnkle = ik != null ? ik.animAnkle[i] : ankle;
            // Bone directions in the character's frame: turning the whole body is not the leg swinging.
            Vector3 th = transform.InverseTransformDirection(knee - hip).normalized, sh = transform.InverseTransformDirection(ankle - knee).normalized;
            Vector3 ath = transform.InverseTransformDirection(aKnee - aHip).normalized, ash = transform.InverseTransformDirection(aAnkle - aKnee).normalized;
            Vector3 thW = Spin(l.thighDir, th, dt), shW = Spin(l.shinDir, sh, dt), athW = Spin(l.aThighDir, ath, dt), ashW = Spin(l.aShinDir, ash, dt);
            if (l.seen >= 2)
            {
                const float D = Mathf.Rad2Deg;
                l.thighAcc = (thW - l.thighW).magnitude / dt * D; l.shinAcc = (shW - l.shinW).magnitude / dt * D;
                l.animThighAcc = (athW - l.aThighW).magnitude / dt * D; l.animShinAcc = (ashW - l.aShinW).magnitude / dt * D;
            }
            l.thighDir = th; l.shinDir = sh; l.aThighDir = ath; l.aShinDir = ash;
            l.thighW = thW; l.shinW = shW; l.aThighW = athW; l.aShinW = ashW;
            l.seen++;

            Vector3 axis = ankle - hip;
            l.kneeDir = KneeDir(hip, knee, ankle); l.animKneeDir = KneeDir(aHip, aKnee, aAnkle);
            l.straight = axis.magnitude / legLen;
            l.atLimit = ik != null && ik.atReachLimit[i];

            l.trail.Enqueue(knee); l.animTrail.Enqueue(aKnee);
            if (l.trail.Count > Trail) { l.trail.Dequeue(); l.animTrail.Dequeue(); }

            float acc = Mathf.Max(l.thighAcc, l.shinAcc);
            maxAcc = Mathf.Max(maxAcc, acc);
            bool whip = l.seen > 2 && acc > SwingLimit;
            if (whip && !l.whipping) { l.whipping = true; l.startFrame = frame; l.startTime = Time.time; l.worst = 0f; }
            if (whip && acc > l.worst)
            {
                l.worst = acc; l.worstPoint = knee;
                bool planted = ik != null && ik.planted[i];
                l.worstText = System.FormattableString.Invariant(
                    $"thigh {l.thighAcc:0} deg/s² (animation alone {l.animThighAcc:0}), shin {l.shinAcc:0} (animation alone {l.animShinAcc:0}), knee points {l.kneeDir:0} deg from forward (animation alone {l.animKneeDir:0}), leg {l.straight:0.000} straight{(l.atLimit ? ", asked to reach past full length" : "")}, foot {(planted ? "planted" : "swinging")}");
            }
            if (!whip && l.whipping) End(l);
        }
        frame++;
    }

    // Which way the knee points, in degrees around the hip-to-ankle line from the character's forward (0 ahead,
    // ±180 behind); NaN when the knee is within 2% of a leg of that line (no meaningful direction).
    float KneeDir(Vector3 hip, Vector3 knee, Vector3 ankle)
    {
        Vector3 axis = ankle - hip, kp = Vector3.ProjectOnPlane(knee - hip, axis), f = Vector3.ProjectOnPlane(transform.forward, axis);
        return kp.magnitude < 0.02f * legLen ? float.NaN : Vector3.SignedAngle(f, kp, axis);
    }

    // Angular velocity (rad/s, axis times rate) that turns direction a into b in dt.
    static Vector3 Spin(Vector3 a, Vector3 b, float dt)
    {
        if (a == Vector3.zero) return Vector3.zero;
        Vector3 c = Vector3.Cross(a, b);
        float s = c.magnitude;
        return s < 1e-7f ? Vector3.zero : c / s * (Mathf.Atan2(s, Vector3.Dot(a, b)) / dt);
    }

    void End(Leg l)
    {
        l.whipping = false;
        l.whips.Add(l.worstPoint);
        string gate = "outside every gate";
        foreach (var g in gates) if (g.Contains(transform.position)) { gate = "body in " + g.name; break; }
        string line = System.FormattableString.Invariant($"leg whip: {l.name} leg {l.worst:0} deg/s², frames {l.startFrame}-{frame - 1} (t {l.startTime:0.00} s), {gate}: {l.worstText}");
        events.Add(line);
        Debug.Log("[Stairs] " + line);
    }

    public void Flush() { foreach (var l in legs) if (l.whipping) End(l); }

    void OnDrawGizmos()
    {
        if (legs == null) return;
        foreach (var l in legs)
        {
            Draw(l.animTrail, new Color(0.1f, 0.2f, 0.6f));
            Draw(l.trail, Color.cyan);
            Gizmos.color = Color.magenta;
            foreach (var w in l.whips) Gizmos.DrawSphere(w, 0.025f);
        }
    }

    static void Draw(Queue<Vector3> q, Color c)
    {
        Gizmos.color = c;
        Vector3? last = null;
        foreach (var p in q) { if (last is Vector3 v) Gizmos.DrawLine(v, p); last = p; }
    }
}
