using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using StarterAssets;
using UnityEngine;

// Measures feet, legs and hips every frame and writes them to measurements/. Three ways it runs:
//  - a scripted run (Stairs menu): walks up every flight of the test climb and back down;
//  - hand play (pressing Play): records whatever you do with WASD, written when you leave Play mode as play-*.csv.
//    Press M the moment you see something wrong: the frame is marked in the file and the Console;
//  - a replay (Stairs/Replay Last Play): drives the character with the inputs of the last hand-play recording, frame
//    by frame with the same frame times, so what you saw can be measured again, and with the stair rules off or on.
// Where each flight starts and ends comes from its StairsGate, so the layout can change freely.
[DefaultExecutionOrder(100)] // LateUpdate after StairsFootIK, so we measure the final pose; the input set in Update is read next frame
public class StairsRun : MonoBehaviour
{
    // Distances from the flights' bottom and top edges, in m. Flights climb along +z.
    const float Margin = 0.3f, TurnPast = 2.4f, StartBefore = 3f; // start and turn well outside the gates (approach 1 m)
    float turnZ, endZ;
    float scale = 1f;
    const float Timeout = 120f, SettleTime = 1f;
    const float PlantedLegs = 0.024173f; // planted = animation holds the foot within this many leg lengths (2 cm on the stock character) of its stored-pose height; same rule as StairsFootIK

    class Foot
    {
        public string name; public Transform upLeg, ankle, toe;
        public float ankleH, toeH, legLen;
        public bool planted; public Vector3 lastAnkle, lastToe; public int spanFrames; public float spanSlide; public string spanSection;
    }

    class Stats
    {
        public float gapMin = float.MaxValue, gapMax = float.MinValue, slideMax, slideSum, stretchMax;
        public float hipMin = float.MaxValue, hipMax = float.MinValue, hipSpeedMax;
        public int plants;
    }

    string runName;
    StarterAssetsInputs input;
    StairsFootIK ik; // present only in "after" runs
    StairsFootSensor sensor;
    StairsSnapSensor snaps;
    StairsLegSensor legSensor;
    bool manual;                          // hand play: record only, the player drives
    string replayPath;                    // replay: the hand-play recording whose inputs drive this run
    struct Rec { public float dt, mx, my, camYaw; public bool sprint; public Vector3 pos; public float yaw; }
    List<Rec> replay;
    float driftMax; int driftFrame = -1;  // how far the replay's body strayed from the recording's
    readonly List<string> marks = new();
    bool markNow;
    Transform cam, hips;
    Foot[] feet;
    readonly Dictionary<string, Stats> stats = new() { ["flat"] = new Stats(), ["stairs"] = new Stats(), ["turn+stop"] = new Stats() };
    readonly StringBuilder csv = new();
    int phase, frame;
    int drillGate; float drillStart;
    const float DrillStop = 0.8f, DrillBack = 0.7f, DrillResume = 1.2f; // s: standing, walking back down, climbing again before steady
    float startTime, stopTime, lastHipsY = float.NaN;
    bool done;

#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin()
    {
        string run = UnityEditor.SessionState.GetString("Stairs.Run", "");
        UnityEditor.SessionState.EraseString("Stairs.Run");
        // The side-by-side demo: a scripted run uses only the character on the gated stairs; the stock one is put away.
        var demo = FindFirstObjectByType<StairsDemoSwitcher>();
        if (run != "" && demo != null) demo.stock.SetActive(false);
        var controller = FindFirstObjectByType<ThirdPersonController>();
        if (run == "")
        {
            // Pressing Play by hand: walk with WASD under the same stair rules, with a camera behind the character.
            if (controller == null) return;
            // The side-by-side demo sets itself up: rules on one character, no recording.
            if (demo != null)
            {
                demo.Begin();
                if (UnityEditor.SessionState.GetBool("Stairs.DemoTest", false)) { UnityEditor.SessionState.EraseBool("Stairs.DemoTest"); demo.StartCoroutine(demo.SelfTest()); }
                return;
            }
            controller.gameObject.AddComponent<StairsFootIK>();
            controller.gameObject.AddComponent<StairsFootSensor>();
            controller.gameObject.AddComponent<StairsSnapSensor>();
            controller.gameObject.AddComponent<StairsLegSensor>();
            Camera.main.gameObject.AddComponent<StairsFollowCamera>().target = controller.CinemachineCameraTarget.transform;
            var rec = controller.gameObject.AddComponent<StairsRun>();
            rec.runName = "play"; rec.manual = true;
            // Save while the scene still exists: by OnDisable the gates were already destroyed and the save failed.
            void Save(UnityEditor.PlayModeStateChange c)
            {
                if (c != UnityEditor.PlayModeStateChange.ExitingPlayMode) return;
                UnityEditor.EditorApplication.playModeStateChanged -= Save;
                if (rec != null && !rec.done && rec.frame > 0) rec.Finish(null);
            }
            UnityEditor.EditorApplication.playModeStateChanged += Save;
            return;
        }
        if (controller == null) { Debug.LogError("[Stairs] no ThirdPersonController in the scene"); UnityEditor.EditorApplication.ExitPlaymode(); return; }
        string[] parts = run.Split('|');
        // Optional second part: scale the whole character before anything measures its bones.
        float scale = parts.Length > 1 ? float.Parse(parts[1], CultureInfo.InvariantCulture) : 1f;
        controller.transform.localScale = Vector3.one * scale;
        if (parts[0] == "after" || parts[0] == "planner") controller.gameObject.AddComponent<StairsFootIK>().stepPlanner = parts[0] == "planner";
        controller.gameObject.AddComponent<StairsFootSensor>(); // clips and snaps are measured with and without the stair rules
        controller.gameObject.AddComponent<StairsSnapSensor>();
        controller.gameObject.AddComponent<StairsLegSensor>();
        var r = controller.gameObject.AddComponent<StairsRun>();
        r.runName = (demo != null ? "demo-" : "") + parts[0]; // demo runs: one ordinary staircase
        r.scale = scale;
        if (parts.Length > 2) { r.replayPath = parts[2]; r.runName = "replay-" + parts[0]; }
        r.Setup();
    }
#endif

    StairsGate[] gates; // sorted from the bottom of the climb up

    // Called right after AddComponent (Awake has run, the Animator hasn't): find the flights and stand in front of the first.
    void Setup()
    {
        if (gates.Length == 0) { Debug.LogError("[Stairs] no measured gates in the scene"); done = true;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.ExitPlaymode();
#endif
            return;
        }
        input.cursorLocked = false; input.cursorInputForLook = false;
        Cursor.lockState = CursorLockMode.None;
        turnZ = gates[^1].Top.z + TurnPast; endZ = gates[0].Bottom.z - StartBefore;
        Vector3 start = new(gates[0].Bottom.x, 0f, endZ); Quaternion rot = Quaternion.identity;
        if (replayPath != null)
        {
            replay = LoadReplay(replayPath);
            start = replay[0].pos; rot = Quaternion.Euler(0f, replay[0].yaw, 0f);
            Drive(replay[0]);
        }
        else Time.captureFramerate = 60; // fixed 1/60 s steps make runs repeatable
        var cc = GetComponent<CharacterController>();
        cc.enabled = false;
        transform.SetPositionAndRotation(start, rot);
        cc.enabled = true;
    }

    // The inputs, frame times and body positions of a hand-play recording.
    static List<Rec> LoadReplay(string path)
    {
        var lines = File.ReadAllLines(path);
        var head = new List<string>(lines[0].Split(','));
        int C(string n) { int k = head.IndexOf(n); if (k < 0) throw new Exception("[Stairs] replay file has no column " + n); return k; }
        int dt = C("dt"), mx = C("move_x"), my = C("move_y"), sp = C("sprint"), cy = C("cam_yaw"), x = C("root_x"), y = C("root_y"), z = C("root_z"), ry = C("root_yaw");
        var list = new List<Rec>();
        for (int i = 1; i < lines.Length; i++)
        {
            var c = lines[i].Split(',');
            float P(int k) => float.Parse(c[k], CultureInfo.InvariantCulture);
            list.Add(new Rec { dt = P(dt), mx = P(mx), my = P(my), sprint = c[sp] == "1", camYaw = P(cy), pos = new Vector3(P(x), P(y), P(z)), yaw = P(ry) });
        }
        return list;
    }

    // Give the controller one recorded frame's input. The controller moves relative to the camera's yaw, and the
    // replay's camera isn't where the player's was, so the stick direction is turned into the world direction the
    // player meant and back into this camera's frame. The frame time is set for the frame the input is used in.
    void Drive(Rec r)
    {
        Vector2 m = new(r.mx, r.my);
        float a = (r.camYaw - cam.eulerAngles.y) * Mathf.Deg2Rad;
        input.move = m == Vector2.zero ? Vector2.zero : new Vector2(m.x * Mathf.Cos(a) + m.y * Mathf.Sin(a), -m.x * Mathf.Sin(a) + m.y * Mathf.Cos(a));
        input.sprint = r.sprint;
        Time.captureDeltaTime = Mathf.Max(r.dt, 1e-4f);
    }

    // Runs before the Animator's first update, so the bones are still in the stored pose.
    void Awake()
    {
        var anim = GetComponent<Animator>();
        input = GetComponent<StarterAssetsInputs>();
        ik = GetComponent<StairsFootIK>();
        sensor = GetComponent<StairsFootSensor>();
        snaps = GetComponent<StairsSnapSensor>();
        legSensor = GetComponent<StairsLegSensor>();
        gates = System.Array.FindAll(FindObjectsByType<StairsGate>(FindObjectsInactive.Exclude), g => g.StepCount > 0);
        System.Array.Sort(gates, (a, b) => a.Bottom.z.CompareTo(b.Bottom.z));
        cam = Camera.main.transform;
        hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        feet = new[] { MakeFoot(anim, "L", true), MakeFoot(anim, "R", false) };
        startTime = Time.time;
        csv.AppendLine("frame,time,dt,phase,section,root_x,root_y,root_z,root_yaw,move_x,move_y,sprint,cam_yaw,mark,hips_y,hips_above_ground," +
            "L_ankle_x,L_ankle_y,L_ankle_z,L_ground,L_toe_ground,L_toe_z,L_heel_gap,L_toe_gap,L_planted,L_stretch," +
            "R_ankle_x,R_ankle_y,R_ankle_z,R_ground,R_toe_ground,R_toe_z,R_heel_gap,R_toe_gap,R_planted,R_stretch,L_clip,R_clip,L_accel,R_accel," +
            "L_thigh_acc,L_shin_acc,L_anim_thigh_acc,L_anim_shin_acc,L_knee_dir,L_anim_knee_dir,L_straight,L_at_limit," +
            "R_thigh_acc,R_shin_acc,R_anim_thigh_acc,R_anim_shin_acc,R_knee_dir,R_anim_knee_dir,R_straight,R_at_limit," +
            "lean,L_knee_y,R_knee_y,L_anim_knee_y,R_anim_knee_y,hips_anim_y,L_clear_y,R_clear_y,L_plan_y,R_plan_y,L_step,R_step");
    }

    Foot MakeFoot(Animator a, string name, bool left)
    {
        var f = new Foot
        {
            name = name,
            upLeg = a.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg),
            ankle = a.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot),
            toe = a.GetBoneTransform(left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes),
        };
        var knee = a.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        f.ankleH = f.ankle.position.y - transform.position.y;
        f.toeH = f.toe.position.y - transform.position.y;
        f.legLen = Vector3.Distance(f.upLeg.position, knee.position) + Vector3.Distance(knee.position, f.ankle.position);
        return f;
    }

    void Update()
    {
        if (done) return;
        if (manual)
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.mKey.wasPressedThisFrame) markNow = true;
            return;
        }
        if (replay != null)
        {
            // This frame's input was given last frame; give the next frame's now. Stop at the recording's end.
            if (frame + 1 >= replay.Count) { Finish(null); return; }
            // Pin the body to where it was in the recording (after the controller has moved it this frame, before the
            // animation and the stair rules run). Without this a 0.1 mm difference on the first frame grew into the
            // body being 24 cm out of step on the stairs, so the frames you marked wouldn't be the frames replayed.
            // shortcut: only the body is pinned; the walk cycle still drifts (a foot's planted/swinging state differs
            // from the recording in about 6% of frames over a 55 s climb), so a marked glitch is near, not exactly
            // on, the same frame. Upgrade by also recording and restoring the Animator's state time each frame.
            var cc = GetComponent<CharacterController>();
            cc.enabled = false;
            transform.SetPositionAndRotation(replay[frame].pos, Quaternion.Euler(0f, replay[frame].yaw, 0f));
            cc.enabled = true;
            Drive(replay[frame + 1]);
            return;
        }
        float t = Time.time - startTime, z = transform.position.z;
        // Halfway up each flight: stop, turn round and walk back down a little, stop, then climb on (phase 3,
        // so the steady-walk measurements stay comparable). Hand play showed most glitches at starts, stops and turns.
        if (phase == 0 && drillGate < gates.Length && z >= (gates[drillGate].Bottom.z + gates[drillGate].Top.z) / 2f) { phase = 3; drillStart = t; }
        if (phase == 3)
        {
            float d = t - drillStart;
            if (d > DrillStop + DrillBack + DrillStop + DrillResume) { phase = 0; drillGate++; }
            else
            {
                bool back = d >= DrillStop && d < DrillStop + DrillBack, still = d < DrillStop || (d >= DrillStop + DrillBack && d < 2f * DrillStop + DrillBack);
                float b = ((back ? 180f : 0f) - cam.eulerAngles.y) * Mathf.Deg2Rad;
                input.move = still ? Vector2.zero : new Vector2(Mathf.Sin(b), Mathf.Cos(b));
                return;
            }
        }
        if (phase == 0 && z >= turnZ) phase = 1;
        else if (phase == 1 && z <= endZ) { phase = 2; stopTime = t; }
        if ((phase == 2 && t - stopTime > SettleTime) || t > Timeout) { Finish(t > Timeout ? "timed out after " + Timeout + " s" : null); return; }

        // ThirdPersonController moves relative to the camera's yaw, so convert the world direction into camera space.
        float a = ((phase == 0 ? 0f : 180f) - cam.eulerAngles.y) * Mathf.Deg2Rad;
        input.move = phase == 2 ? Vector2.zero : new Vector2(Mathf.Sin(a), Mathf.Cos(a));
    }

    // LateUpdate runs after the Animator (and any IK), so these are the final bone positions for the frame.
    void LateUpdate()
    {
        if (done) return;
        Vector3 root = transform.position;
        // Hips are sorted by where the body is; each foot by whether that foot is over a step.
        // The turn on the landing and the final stop slide for their own reasons, so keep them out of "flat".
        string offStairs = root.z > gates[^1].Top.z + Margin || phase == 2 ? "turn+stop" : "flat";
        string section = OverSteps(root.z, Margin) ? "stairs" : offStairs;
        var row = new List<string> { frame.ToString(), F(Time.time - startTime), F(Time.deltaTime), phase.ToString(), section, F(root.x), F(root.y), F(root.z),
            F(transform.eulerAngles.y), F(input.move.x), F(input.move.y), input.sprint ? "1" : "0", F(cam.eulerAngles.y), markNow ? (marks.Count + 1).ToString() : "", F(hips.position.y) };
        if (markNow)
        {
            markNow = false;
            string gate = "outside every gate";
            foreach (var g in gates) if (g.Contains(root)) { gate = "body in " + g.name; break; }
            string m = FormattableString.Invariant($"MARK {marks.Count + 1}: frame {frame} (t {Time.time - startTime:0.00} s), body at ({root.x:0.00}, {root.y:0.00}, {root.z:0.00}), {gate}");
            marks.Add(m); Debug.Log("[Stairs] " + m);
        }
        if (replay != null && frame < replay.Count)
        {
            float d = Vector3.Distance(root, replay[frame].pos);
            if (d > driftMax) driftMax = d;
            if (driftFrame < 0 && d > 0.05f) driftFrame = frame;
        }

        float supportGround = float.MaxValue; // lowest surface under a planted foot
        var footCols = new List<string>();
        for (int i = 0; i < feet.Length; i++)
        {
            var f = feet[i];
            Vector3 a = f.ankle.position, to = f.toe.position;
            float gA = Ground(a), gT = Ground(to);
            float heel = a.y - f.ankleH - gA, toe = to.y - f.toeH - gT;
            float stretch = Vector3.Distance(f.upLeg.position, a) / f.legLen;
            // "Planted" comes from the animation's pose, before IK moved the foot.
            float animAnkle = ik != null ? ik.animAnkleY[i] : a.y - root.y, animToe = ik != null ? ik.animToeY[i] : to.y - root.y;
            float tol = PlantedLegs * f.legLen;
            bool heelDown = animAnkle - f.ankleH < tol, toeDown = animToe - f.toeH < tol;
            // A foot the IK is moving through a step of its own is in the air, whatever the animation says.
            // With the step planner on, the planner says which feet it holds (it can hold a foot the animation lifted).
            bool planted = ik != null && ik.stepPlanner ? ik.held[i] : (heelDown || toeDown) && !(ik != null && ik.stepping[i]);
            string footSection = OverSteps(a.z, 0f) ? "stairs" : offStairs;
            var fs = stats[footSection];

            if (planted)
            {
                float gap = Mathf.Min(heel, toe);
                fs.gapMin = Mathf.Min(fs.gapMin, gap); fs.gapMax = Mathf.Max(fs.gapMax, gap);
                supportGround = Mathf.Min(supportGround, gA);
                if (!f.planted) { f.spanFrames = 0; f.spanSlide = 0; f.spanSection = footSection; }
                // Follow the part of the foot on the ground, so rolling over the toes doesn't count as sliding.
                else f.spanSlide += Flat(toeDown ? to - f.lastToe : a - f.lastAnkle).magnitude;
                f.spanFrames++;
            }
            else if (f.planted) EndSpan(f);
            f.planted = planted; f.lastAnkle = a; f.lastToe = to;
            fs.stretchMax = Mathf.Max(fs.stretchMax, stretch);
            footCols.AddRange(new[] { F(a.x), F(a.y), F(a.z), F(gA), F(gT), F(to.z), F(heel), F(toe), planted ? "1" : "0", F(stretch) });
        }

        var s = stats[section];
        float hipAbove = supportGround == float.MaxValue ? float.NaN : hips.position.y - supportGround;
        if (!float.IsNaN(hipAbove)) { s.hipMin = Mathf.Min(s.hipMin, hipAbove); s.hipMax = Mathf.Max(s.hipMax, hipAbove); }
        if (!float.IsNaN(lastHipsY)) s.hipSpeedMax = Mathf.Max(s.hipSpeedMax, Mathf.Abs(hips.position.y - lastHipsY) / Time.deltaTime);
        lastHipsY = hips.position.y;

        row.Add(F(hipAbove)); row.AddRange(footCols);
        foreach (var sf in sensor.feet) row.Add(F(sf.depth)); // how deep the foot is inside a step (m), 0 if clear
        foreach (var sf in snaps.feet) row.Add(F(sf.accel));  // ankle acceleration (m/s²)
        foreach (var l in legSensor.legs) row.AddRange(new[] { F(l.thighAcc), F(l.shinAcc), F(l.animThighAcc), F(l.animShinAcc), F(l.kneeDir), F(l.animKneeDir), F(l.straight), l.atLimit ? "1" : "0" });
        // Lean (degrees) and knee heights, final and from the animation alone (world y), for judging leg lift.
        row.Add(F(ik != null ? ik.LeanDegrees : 0f));
        foreach (var l in legSensor.legs) row.Add(F(l.low.position.y));
        for (int i = 0; i < 2; i++) row.Add(F(ik != null ? ik.animKnee[i].y : legSensor.legs[i].low.position.y));
        row.Add(F(ik != null ? ik.animHipsY : hips.position.y));
        // What clip clearance and the planned swing each added to the ankle's height (m), from StairsFootIK's layer split.
        for (int i = 0; i < 2; i++) row.Add(F(ik != null ? ik.layers[i][6].y : 0f));
        for (int i = 0; i < 2; i++) row.Add(F(ik != null ? ik.layers[i][8].y : 0f));
        // Step planner: how far through its step each foot is (-1 = held, or the planner is off).
        for (int i = 0; i < 2; i++) row.Add(F(ik != null && ik.stepPlanner ? ik.stepProgress[i] : -1f));
        csv.AppendLine(string.Join(",", row));
        frame++;
    }

    // Slide = total sideways travel of the grounded part of the foot during one plant.
    void EndSpan(Foot f)
    {
        if (f.spanFrames < 3) return; // ignore one- or two-frame touches
        var s = stats[f.spanSection];
        s.plants++; s.slideSum += f.spanSlide; s.slideMax = Mathf.Max(s.slideMax, f.spanSlide);
    }

    static Vector2 Flat(Vector3 v) => new(v.x, v.z);

    // Is z over (or within margin of) some flight's steps?
    bool OverSteps(float z, float margin)
    {
        foreach (var g in gates) if (z >= g.Bottom.z - margin && z <= g.Top.z + margin) return true;
        return false;
    }

    void Finish(string error)
    {
        done = true;
        input.move = Vector2.zero;
        foreach (var f in feet) if (f.planted) EndSpan(f);
        sensor.Flush();
        snaps.Flush();
        legSensor.Flush();

        var summary = new StringBuilder();
        summary.AppendLine($"run {runName}: {frame} frames, {Time.time - startTime:0.00} s" + (error != null ? ", ERROR " + error : ""));
        // compare_runs.py reads this line.
        summary.AppendLine(FormattableString.Invariant($"character scale {scale:0.00}, leg {feet[0].legLen:0.0000}"));
        foreach (var g in gates)
            summary.AppendLine(FormattableString.Invariant($"flight {g.name.Replace("Gate", "")}: steps from z {g.Bottom.z:0.0000} to {g.Top.z:0.0000}, rise {g.Rise:0.0000}, run {g.Run:0.0000}, {g.StepCount} steps, footfalls per tread {StairsFootIK.FootfallsPerTread(g.Run, g.Rise, feet[0].legLen)}"));
        if (ik != null && ik.clip != null) summary.AppendLine(ik.clip.report);
        summary.AppendLine("feet are sorted by whether the foot is over a step; hips by where the body is");
        summary.AppendLine("gap: sole height above the surface under it while planted (+ floating, - sinking in); 0 = as low as in the stored pose");
        summary.AppendLine("slide: sideways travel of the grounded part of the foot (heel or toes) during one plant");
        foreach (var kv in stats)
        {
            var s = kv.Value;
            summary.AppendLine($"{kv.Key}: {s.plants} plants, slide max {s.slideMax * 100:0.0} cm / mean {(s.plants > 0 ? s.slideSum / s.plants * 100 : 0):0.0} cm, " +
                $"gap {s.gapMin * 100:0.0} to {s.gapMax * 100:0.0} cm, leg stretch max {s.stretchMax:0.000}, " +
                $"hips above the lowest planted foot's surface {s.hipMin * 100:0.0} to {s.hipMax * 100:0.0} cm, hip vertical speed max {s.hipSpeedMax:0.00} m/s");
        }

        summary.AppendLine($"clips (any part of a foot more than {StairsFootSensor.Tolerance * 1000f:0} mm inside a step or the ground): {sensor.clips.Count}");
        foreach (var c in sensor.clips) summary.AppendLine("  " + c);
        summary.AppendLine(FormattableString.Invariant($"snaps (ankle acceleration above {snaps.SnapLegs:0} legs/s², {snaps.SnapLegs * feet[0].legLen:0} m/s²; largest this run {snaps.maxAccel:0} m/s²): {snaps.events.Count}"));
        foreach (var kv in snaps.blameCount) summary.AppendLine($"  blamed on {kv.Key} (body in a gate): {kv.Value}");
        foreach (var c in snaps.events) summary.AppendLine("  " + c);
        summary.AppendLine(FormattableString.Invariant($"leg whips (thigh or shin turning harder than {legSensor.SwingLimit:0} deg/s²; largest this run {legSensor.maxAcc:0}): {legSensor.events.Count}"));
        foreach (var c in legSensor.events) summary.AppendLine("  " + c);
        if (ik != null && ik.stepPlanner)
            summary.AppendLine($"step planner rules: {ik.spSteps} steps; landed not on a single tread {ik.spOffTread}; cut short {ik.spCut}; frames with both feet in the air {ik.spBothAir}; frames clip clearance moved a foot {ik.spClearFrames}");
        summary.AppendLine($"marks (M pressed): {marks.Count}");
        foreach (var c in marks) summary.AppendLine("  " + c);
        if (replay != null) summary.AppendLine(FormattableString.Invariant($"replay of {Path.GetFileName(replayPath)}: body strayed up to {driftMax * 100:0.0} cm from the recording") + (driftFrame >= 0 ? $", first past 5 cm at frame {driftFrame}" : ""));

        string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "../measurements"));
        Directory.CreateDirectory(dir);
        string stem = Path.Combine(dir, $"{runName}-climb{(scale == 1f ? "" : FormattableString.Invariant($"-x{scale:0.00}"))}-{System.DateTime.Now:yyyyMMdd-HHmmss}");
        File.WriteAllText(stem + ".csv", csv.ToString());
        File.WriteAllText(stem + ".txt", summary.ToString());
        foreach (var line in summary.ToString().TrimEnd().Split('\n')) Debug.Log("[Stairs] " + line.TrimEnd());
        Debug.Log("[Stairs] wrote " + stem + ".csv");
        if (error != null) Debug.LogError("[Stairs] run " + error);

        Time.captureFramerate = 0; Time.captureDeltaTime = 0f;
#if UNITY_EDITOR
        if (!manual) UnityEditor.EditorApplication.ExitPlaymode();
#endif
    }

    // Hand play is written when Play mode ends (see Begin).

    static float Ground(Vector3 p) => Physics.Raycast(p + Vector3.up, Vector3.down, out var hit, 3f, 1) ? hit.point.y : float.NaN; // layer mask 1 = Default: stairs, not the character
    static string F(float v) => v.ToString("0.0000", CultureInfo.InvariantCulture);
}
