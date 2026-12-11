using UnityEngine;

// Clip analysis (DESIGN-step-planner.md, milestone 2): sample the walk clip once at startup, on this character's own
// bones, and measure when each foot lifts and lands, where it lands relative to the body, and the swing's path.
// Distances are fractions of leg length, so every body size and rig measures its own values.
// The walk is animated in place: a planted foot moves backward relative to the body at the clip's own pace, so a foot
// is on the ground while it moves backward at about that pace, and swinging while it moves forward.
public class StairsClipAnalysis
{
    public class Foot
    {
        public float liftOff, landing;         // fractions of the cycle
        public float swingTime;                // seconds, at the clip's own pace
        public float landAlong, landSide;      // ankle relative to the body at landing, in legs (forward, right)
        public float peakLift;                 // highest the sole goes above the ground in the swing, in legs
        public float landPitch, liftPitch;     // heel-to-toe angle above horizontal at landing and lift-off, degrees
        public Vector3[] path;                 // per sample through the swing: (progress 0-1, side offset, lift), in legs
    }
    public string clipName;
    public float cycleTime, speedLegs, hipsTravelLegs;
    public readonly Foot[] feet = new Foot[2];
    public string report;
    const int N = 60; // samples per cycle

    // ankles, toes: left then right. restAnkleY, restToeY: their heights above the root in the stored pose (world m).
    public static StairsClipAnalysis Run(Animator a, Transform hips, Transform[] ankles, Transform[] toes, float[] restAnkleY, float[] restToeY, float leg)
    {
        // shortcut: finds the walk by name in the controller ("Walk"); if a rig's controller names it differently, pass it in.
        AnimationClip clip = null;
        foreach (var c in a.runtimeAnimatorController.animationClips) if (c.name.Contains("Walk")) { clip = c; break; }
        if (clip == null) return new StairsClipAnalysis { report = "clip analysis: no clip with \"Walk\" in its name" };

        // Sampling poses the character: keep every bone's pose and put it back after.
        var t = a.transform;
        var bones = a.GetComponentsInChildren<Transform>();
        var lp = new Vector3[bones.Length]; var lr = new Quaternion[bones.Length];
        for (int b = 0; b < bones.Length; b++) { lp[b] = bones[b].localPosition; lr[b] = bones[b].localRotation; }
        Vector3 rootPos = t.position; Quaternion rootRot = t.rotation;

        var along = new float[2, N]; var side = new float[2, N]; var h = new float[2, N]; var pitch = new float[2, N]; var hipsAlong = new float[N];
        for (int k = 0; k < N; k++)
        {
            clip.SampleAnimation(a.gameObject, clip.length * k / N);
            Vector3 o = t.position, f = t.forward, r = t.right;
            hipsAlong[k] = Vector3.Dot(hips.position - o, f);
            for (int i = 0; i < 2; i++)
            {
                Vector3 p = ankles[i].position - o, q = toes[i].position - o;
                along[i, k] = Vector3.Dot(p, f); side[i, k] = Vector3.Dot(p, r);
                h[i, k] = Mathf.Max(0f, Mathf.Min(p.y - restAnkleY[i], q.y - restToeY[i]));
                Vector3 d = q - p;
                pitch[i, k] = Mathf.Atan2(d.y, new Vector2(Vector3.Dot(d, f), Vector3.Dot(d, r)).magnitude) * Mathf.Rad2Deg;
            }
        }
        t.SetPositionAndRotation(rootPos, rootRot);
        for (int b = 0; b < bones.Length; b++) { bones[b].localPosition = lp[b]; bones[b].localRotation = lr[b]; }

        var res = new StairsClipAnalysis { clipName = clip.name, cycleTime = clip.length };
        float dt = clip.length / N;
        int W(int k) => (k % N + N) % N;
        float Back(int i, int k) => -(along[i, W(k + 1)] - along[i, W(k - 1)]) / (2f * dt); // backward speed of the ankle, m/s
        // The clip's pace: the median backward speed of a foot while its sole is on the ground.
        var ground = new System.Collections.Generic.List<float>();
        for (int i = 0; i < 2; i++) for (int k = 0; k < N; k++) if (h[i, k] < 0.01f * leg) ground.Add(Back(i, k));
        ground.Sort();
        float speed = ground.Count > 0 ? ground[ground.Count / 2] : 0f;
        res.speedLegs = speed / leg;
        float hmin = float.MaxValue, hmax = float.MinValue; foreach (var y in hipsAlong) { hmin = Mathf.Min(hmin, y); hmax = Mathf.Max(hmax, y); }
        res.hipsTravelLegs = (hmax - hmin) / leg;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(FormattableString($"clip analysis ({clip.name}, cycle {clip.length:0.000} s): planted foot moves back at {res.speedLegs:0.000} legs/s ({speed:0.000} m/s); hips move {res.hipsTravelLegs:0.000} legs along over the cycle"));
        for (int i = 0; i < 2; i++)
        {
            // On the ground = moving backward at more than half the clip's pace. The stance is the longest such run (cyclic).
            int bestStart = -1, bestLen = 0;
            for (int s = 0; s < N; s++)
            {
                if (!(Back(i, s) > 0.5f * speed) || Back(i, s - 1) > 0.5f * speed) continue; // runs start here
                int n = 0; while (n < N && Back(i, s + n) > 0.5f * speed) n++;
                if (n > bestLen) { bestLen = n; bestStart = s; }
            }
            var ft = res.feet[i] = new Foot();
            if (bestStart < 0 || bestLen >= N) { sb.AppendLine($"  {(i == 0 ? "L" : "R")}: no stance found"); continue; }
            int land = bestStart, lift = W(bestStart + bestLen);
            ft.landing = land / (float)N; ft.liftOff = lift / (float)N;
            int swing = W(land - lift);
            ft.swingTime = swing * dt;
            ft.landAlong = along[i, land] / leg; ft.landSide = side[i, land] / leg;
            ft.landPitch = pitch[i, land]; ft.liftPitch = pitch[i, lift];
            ft.path = new Vector3[swing + 1];
            float a0 = along[i, lift], a1 = along[i, land], s0 = side[i, lift], s1 = side[i, land];
            for (int n = 0; n <= swing; n++)
            {
                int k = W(lift + n);
                float prog = Mathf.Abs(a1 - a0) > 1e-4f ? (along[i, k] - a0) / (a1 - a0) : n / (float)swing;
                ft.path[n] = new Vector3(prog, (side[i, k] - Mathf.Lerp(s0, s1, prog)) / leg, h[i, k] / leg);
                ft.peakLift = Mathf.Max(ft.peakLift, h[i, k] / leg);
            }
            float pmin = float.MaxValue, pmax = float.MinValue; foreach (var p in ft.path) { pmin = Mathf.Min(pmin, p.x); pmax = Mathf.Max(pmax, p.x); }
            sb.AppendLine(FormattableString($"  {(i == 0 ? "L" : "R")}: lands at {ft.landing:0.000}, lifts at {ft.liftOff:0.000} of the cycle; swing {ft.swingTime:0.000} s, stance {clip.length - ft.swingTime:0.000} s; ") + FormattableString(
                $"lands {ft.landAlong:0.000} legs ahead, {ft.landSide:0.000} to the side; stride {(a1 - a0) / leg:0.000} legs; peak lift {ft.peakLift:0.000} legs; ") + FormattableString(
                $"toe pitch {ft.landPitch:0} deg at landing, {ft.liftPitch:0} at lift-off; swing progress runs {pmin:0.00} to {pmax:0.00}"));
        }
        res.report = sb.ToString().TrimEnd();
        return res;
    }
    static string FormattableString(System.FormattableString s) => System.FormattableString.Invariant(s);
}
