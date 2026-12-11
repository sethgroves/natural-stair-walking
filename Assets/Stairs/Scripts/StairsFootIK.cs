using StarterAssets;
using UnityEngine;

// Foot placement, hip adjustment and stride matching, applied on top of the Animator's pose every frame.
// The animation thinks the ground is flat at the character's root. Each foot keeps the height the
// animation gives it, but measured from the surface under that foot instead of from the root.
// The hips move by the lower foot's offset so both legs can reach, and a two-bone solve bends each leg.
// On stairs the character slows down while the walk keeps its rhythm, and each stride is shortened
// so every footfall lands one step further on. Step sizes come from the StairsGate the character is in.
// Every distance and speed is a fraction of this character's own leg length (hip to ankle), measured from
// its bones, so a smaller or larger body follows the same rules. The fractions reproduce the numbers first
// tuned on the Starter Assets character, whose leg is 0.827 m.
[DefaultExecutionOrder(50)] // Update after ThirdPersonController sets the animation speed; LateUpdate before StairsRun measures
public class StairsFootIK : MonoBehaviour
{
    const float HipSmoothTime = 0.1f; // seconds for the hips to mostly catch up with the ground they follow
    float hipVel;
    [Header("Layers (switch off to see what each one adds)")]
    public bool lean = true, plannedSwings = true, groundFollowing = true, strideShortening = true, landingAim = true, footPinning = true, ownSteps = true, clipClearance = true;
    [Header("Step planner (see DESIGN-step-planner.md); off = the older layers above")]
    public bool stepPlanner;
    public StairsClipAnalysis clip; // the walk clip measured on this character at startup
    // Rule checks, counted while the step planner runs (StairsRun reports them): steps taken, steps that landed with the
    // foot over more than one surface height (not on a single tread), steps ended before their time, frames with both
    // feet in the air, frames where clip clearance had to move a foot.
    [System.NonSerialized] public int spSteps, spOffTread, spCut, spBothAir, spClearFrames;
    public float maxOffsetLegs = 0.60432f;       // never move a foot more than this from the animation (0.5 m on a 0.827 m leg)
    const float WeightFadeTime = 0.3f;
    const float PlantedLegs = 0.024173f;  // planted = animation holds the foot within this of its resting height (2 cm)
    const float LandShiftLegs = 1.20864f; // per second, how fast a swinging foot drifts toward its corrected landing spot (1 m/s)
    // The walk clip's own pace: how far the body should travel per second for the feet not to slide (2 m/s).
    // shortcut: both numbers are measured from this one walk clip; measure them from the animation if the clip changes.
    const float WalkSpeedLegs = 2.41727f;
    const float MaxLockLegs = 0.3f;       // a pinned foot this far behind where the animation puts it takes its own step
    const float SettleLegs = 0.1f;        // when the body has stopped, a foot this far out of place steps back under it
    const float StepLiftLegs = 0.12f;     // how high a step of the script's own lifts the foot (10 cm on a 0.83 m leg)
    const float FootfallTime = 0.483f; // the stock walk puts a footfall every 29 frames at 60 fps, whatever the body size

    // How many footfalls this leg takes on each tread: as few as possible without a footfall longer than the
    // longest stair step. On stairs a step is never longer than StairStepLegs of a leg minus the step's height
    // (the higher the foot has to go, the less far forward it reaches), and never longer than the flat walk's own
    // stride. Ordinary treads get one footfall; long treads get several, evenly spaced.
    // shortcut: StairStepLegs is judged by eye: 1.1 lets the stock character step 70 cm up an 18 cm riser, so a
    // 140 cm tread takes two normal-looking steps (0.85 split it into three 47 cm steps, a shuffle the user called
    // "walks like an old man"); never fewer than one per tread (no skipping steps).
    const float StairStepLegs = 1.1f;
    const float StairsTurnSmooth = 3f; // times the controller's own turn smoothing, at full gate weight
    const float MaxNudge = 0.25f; // the most the body speeds up or slows down to get in step with the stairs
    const float NudgeRate = 8f;   // how fast that change of pace eases in and out (per second)
    float nudge;
    public static int FootfallsPerTread(float run, float rise, float leg) =>
        Mathf.Max(1, Mathf.CeilToInt(run / Mathf.Min(WalkSpeedLegs * leg * FootfallTime, Mathf.Max(StairStepLegs * leg - rise, 0.05f * leg)) - 1e-4f));
    float FootfallDistance(StairsGate g) => g.Run / FootfallsPerTread(g.Run, g.Rise, leg);

    // How far through a gate's approach point p is (0 = at or outside the gate's edge, 1 = at the first or top
    // step's edge and anywhere on the steps), and the gate p is in. Speed and stride ease in over the whole
    // approach (SpeedBlend); foot and hip adjustments ease in between 0.35 and 0.65 of it (IkWeight), so they are
    // fully on before the first footfall on a step and while the controller steps the body onto the landing (easing
    // them in over 0.35-0.85 snapped the small character's feet there). Each foot only takes up a new weight while
    // it is in the air (see Leg.w): the weight used to change under planted, pinned feet, which slid at 1.0-1.3 m/s
    // at every gate edge. A planted foot still holding weight in the outer 0.35 is eased off, reaching 0 at the
    // edge (with no room for that, over 0-0.5, the slide came back). Both blends are exactly 0 at the gate's edge:
    // outside a gate this script changes nothing, and the walk, run and sprint play exactly as the character's own
    // controller makes them.
    static float SpeedBlend(float t) => Mathf.SmoothStep(0f, 1f, t);
    static float IkWeight(float t) => Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 0.35f) / 0.3f));
    static float StairsBlend(StairsGate[] gates, Vector3 p, out StairsGate inside)
    {
        foreach (var g in gates)
            if (g.StepCount > 0 && g.Contains(p))
            {
                Vector3 up = g.UpDirection;
                float u = Vector3.Dot(p - g.Bottom, up), len = Vector3.Dot(g.Top - g.Bottom, up);
                float ramp = Mathf.Max((g.size.z - len) / 2f, 1e-3f); // the approach at each end
                float outside = Mathf.Max(0f, -u, u - len);           // distance from the steps along the stairs
                inside = g;
                return Mathf.Clamp01(1f - outside / ramp);
            }
        inside = null;
        return 0f;
    }

    ThirdPersonController controller;
    CharacterController body;
    Animator anim;
    static readonly int SpeedParam = Animator.StringToHash("Speed");
    float leg, maxOffset, walkSpeed, walkParam, stairsBlend, stride = 1f; // stride: 1 = animation's own stride, < 1 = shortened
    StairsGate[] gates;
    StairsGate gate;  // the gate the character is in, or null
    BoxCollider probe; // for pushing feet out of steps (Clearance)
    float gateT; // how far into the gate's approach the body is (see StairsBlend)
    float baseMove, baseSprint, baseTurn, ikWeight, turnRate; Vector3 lastFwd; // the controller's own speeds, restored outside gates; see IkWeight
    StarterAssetsInputs input;

    // Foot heights above the root before IK, so StairsRun can tell when the animation means a foot to be planted.
    public readonly float[] animAnkleY = new float[2], animToeY = new float[2];
    // True while the script is moving a foot through a step of its own: that foot is in the air, whatever the animation says.
    public readonly bool[] stepping = new bool[2];
    public readonly bool[] planted = new bool[2]; // the animation means this foot to be on the ground
    public readonly bool[] held = new bool[2];    // the rules hold this foot on the ground (see LateUpdate)
    public readonly float[] stepProgress = new float[2]; // step planner: how far through its step a foot is, -1 if planted
    // Each frame, the final ankle position of each foot split into what each layer of these rules contributed
    // (they add up to it), for StairsSnapSensor to blame sudden jolts on.
    public static readonly string[] LayerNames = { "animation and body", "ground following", "stride shortening", "landing aim",
        "foot pinning", "own step lift", "clip clearance", "leg too short", "planned swing" };
    public readonly Vector3[][] layers = { new Vector3[9], new Vector3[9] };
    public readonly Vector3[] animAnkle = new Vector3[2]; // where the animation alone put each ankle this frame
    public readonly Vector3[] animHip = new Vector3[2], animKnee = new Vector3[2]; // and each hip joint and knee, for StairsLegSensor
    public readonly bool[] atReachLimit = new bool[2]; // the leg solve was asked for more than the leg can reach (fully straight)

    class Leg { public Transform up, low, foot, toe; public float groundY, offset, reach, restAnkleY, restToeY; public Vector3 shift; public bool planted; public float landShift, landTarget;
        public float liftPhase = -1f, swingPhase = -1f, strikeAlong, strikeMid; public bool liftSteady; public bool aiming; public Vector3 aimCentre, aimAxis, predBody, predFwd; public float aimCell;
        public Vector3 lockPoint, lockOffset; public bool lockOnToe;
        public bool stepping; public float stepT, lift; public Vector3 stepFrom;
        public StairsFootSensor.Part[] parts; public Vector3 lastTarget; public float clear, floorY, floorVel, groundVel; public bool floorSet; public Vector3 animPos, strideShift;
        public bool planActive, justLifted; public Vector3 planStart, planEnd, planPos, lastFinal, ruleTarget; public Vector3 bendDir, bendVel, lastClear, clearHold, clearHoldVel; public float planA, planAVel, surfCorr, surfCorrVel, lastSurf, lastTau, planLift0, strikeSide, planTau; public bool wasPlanted; public Vector3 planEndVel; public bool planEndSet; public bool sideKnown; public Vector3 footSide; public Quaternion restFootRot; public float restFront, restBack, planStartSurf, planStartErr, w, gw;
        // Step planner state (see StepPlanner).
        public int animSwings, spServed; public float animLiftTime, swingSec, spT, spDur, spCell; public bool spStepping, spLockSet, spUseToe, spFromStep; public Vector3 spLock, spLockAnkle, spShift, spMid, spAxis; } // w: this foot's share of ikWeight, held while planted // see LateUpdate and Clearance
    const float SwingSlack = 5f; // each cm the animation lifts a foot lets the hips sit 5 cm above that foot's reach limit
    Transform hips, spine;
    Leg[] legs;
    // Leaning into the climb: people bend forward from the waist going up stairs, more the steeper they are. The upper
    // body pitches forward by LeanPerSlope of the flight's slope (2° on the 7° Long flight, 10° on the 41° Steep one),
    // only while moving up the flight; going down stays upright. Eased in and out so turning around doesn't snap.
    // shortcut: LeanPerSlope is judged by eye against stair-climbing studies (5-10° extra on ordinary stairs); no
    // lean going down, because the user found the descent's posture fine on the steep flight.
    const float LeanPerSlope = 0.25f, LeanSmoothTime = 0.3f;
    float leanDeg, leanVel;
    public float LeanDegrees => leanDeg;
    public float animHipsY; // the hips' height as the animation alone put them this frame (world y)
    int stateHash;
    float cyclePhase, cycleRate = 1f / (2f * FootfallTime); // walk cycles per second; one cycle = two footfalls
    float hipGroundY, hipAtLanding = float.NaN; Vector3 lastBodyPos; // see the hips in LateUpdate
    bool started;

    void Awake()
    {
        var a = anim = GetComponent<Animator>();
        hips = a.GetBoneTransform(HumanBodyBones.Hips);
        spine = a.GetBoneTransform(HumanBodyBones.Spine);
        legs = new[] { MakeLeg(a, true), MakeLeg(a, false) };
        legs[0].parts = StairsFootSensor.BuildParts(transform, a, true);
        legs[1].parts = StairsFootSensor.BuildParts(transform, a, false);
        foreach (var g in legs) // how far the flat foot reaches ahead of and behind its ankle (stored pose)
        {
            StairsFootSensor.Extent(g.parts, Vector3.zero, transform.forward, out float back, out float front);
            float at = Vector3.Dot(g.foot.position, transform.forward);
            g.restFront = front - at; g.restBack = at - back;
        }
        probe = StairsFootSensor.MakeProbe("FootIKProbe");
        controller = GetComponent<ThirdPersonController>();
        body = GetComponent<CharacterController>();
        leg = (legs[0].reach + legs[1].reach) / 2f / 0.999f;
        maxOffset = maxOffsetLegs * leg;
        StairsGate.SideMargin = 0.5f * leg;
        walkSpeed = WalkSpeedLegs * leg;
        walkParam = baseMove = controller.MoveSpeed; // the animation Speed value at which Starter Assets plays the walk clip
        baseSprint = controller.SprintSpeed; baseTurn = controller.RotationSmoothTime;
        input = GetComponent<StarterAssetsInputs>();
        gates = FindObjectsByType<StairsGate>(FindObjectsInactive.Exclude);
        Debug.Log($"[Stairs] leg {leg:0.0000} m: walk {walkSpeed:0.000} m/s, max foot offset {maxOffset:0.000} m");
        // Last, after every measurement of the stored pose: it samples the walk clip and puts the pose back.
        clip = StairsClipAnalysis.Run(a, hips, new[] { legs[0].foot, legs[1].foot }, new[] { legs[0].toe, legs[1].toe },
            new[] { legs[0].restAnkleY, legs[1].restAnkleY }, new[] { legs[0].restToeY, legs[1].restToeY }, leg);
        Debug.Log("[Stairs] " + clip.report);
    }

    // Slow down on stairs so the travel per footfall equals one step, but keep the walk animation at full pace.
    void Update()
    {
        float t = StairsBlend(gates, transform.position, out gate);
        stairsBlend = SpeedBlend(t); ikWeight = IkWeight(t); gateT = t;
        float stairsSpeed = gate != null ? FootfallDistance(gate) / FootfallTime : walkSpeed;
        stride = Mathf.Lerp(1f, stairsSpeed / walkSpeed, stairsBlend);
        // Getting in step: if the swinging foot has to be moved to land in the middle of its spot, the body
        // speeds up or slows down a little (at most MaxNudge of its pace) so it catches up with that spot itself.
        // Without this a body that came onto the stairs out of step stayed out of step, and every foot had to
        // reach far from the body to land in place (35 cm ahead of the body going down a 50 cm tread: straight legs).
        // The body takes half the correction and the foot the rest, so the two don't overshoot together; the nudge
        // is eased in and also applied to the stride, so planted feet don't slide while the body changes pace.
        float want = 0f;
        foreach (var l in legs) if (!l.planted && l.aiming) want = Mathf.Clamp(0.5f * l.landTarget / FootfallTime / (walkSpeed * stride), -MaxNudge, MaxNudge);
        nudge = Mathf.Lerp(nudge, want, 1f - Mathf.Exp(-NudgeRate * Time.deltaTime));
        if (gate == null) nudge = 0f;
        stride *= 1f + nudge;
        // The controller's own walk and sprint speeds, eased toward stair pace through the approach. Sprinting
        // onto stairs slows to the same stair pace as walking.
        float stairsPace = stairsSpeed * (1f + nudge);
        controller.MoveSpeed = Mathf.Lerp(baseMove, stairsPace, stairsBlend);
        controller.SprintSpeed = Mathf.Lerp(baseSprint, stairsPace, stairsBlend);
        // Turns slowed on stairs: the controller spun 175 deg in 0.3 s (peak 1096 deg/s) with no turning steps in the
        // walk, so pinned feet were dragged at their limit and a landing foot jumped 31 cm. Peak turn speed scales with
        // 1/smooth time, so 3x the smooth time gives ~360 deg/s, about one step of each foot per half turn.
        controller.RotationSmoothTime = Mathf.Lerp(baseTurn, StairsTurnSmooth * baseTurn, stairsBlend);
        if (stairsBlend <= 0f) return;
        // On stairs the legs play the walk at its own pace, scaled down only while the body is speeding up
        // from a stop or slowing to one. (The controller's own value lags behind speed changes, which
        // briefly pushed the animation toward a run when slowing down for stairs.) Eased in from the
        // controller's own value through the approach.
        Vector3 v = body.velocity; v.y = 0f;
        float target = input != null && input.sprint ? controller.SprintSpeed : controller.MoveSpeed;
        // Never blended below the stair value from underneath: the controller's own value is still low after stair
        // pace and lags the body, and anything below the walk mixes in idle, which halved the walk's cadence just as
        // the body sped up leaving a gate (steps of 1.4 m). From above (slowing from a run) it blends as before.
        float own = anim.GetFloat(SpeedParam), stairValue = walkParam * Mathf.Min(1f, v.magnitude / Mathf.Max(target, 1e-3f));
        anim.SetFloat(SpeedParam, own < stairValue ? Mathf.Lerp(own, stairValue, Mathf.SmoothStep(0f, 1f, Mathf.Min(1f, 4f * stairsBlend)))
                                                   : Mathf.Lerp(own, stairValue, stairsBlend));
        // Hand the value back to the controller too: its private smoothing otherwise sat at stair pace for the
        // whole flight and needed ~0.3 s past the gate to climb back to the walk, slowing the cadence to 0.7.
        AnimBlendField.SetValue(controller, anim.GetFloat(SpeedParam));
    }
    // shortcut: reflection on Starter Assets' private field; if the controller is replaced or renamed, this throws at startup.
    static readonly System.Reflection.FieldInfo AnimBlendField = typeof(StarterAssets.ThirdPersonController)
        .GetField("_animationBlend", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    static Leg MakeLeg(Animator a, bool left)
    {
        var l = new Leg
        {
            up = a.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg),
            low = a.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg),
            foot = a.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot),
            toe = a.GetBoneTransform(left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes),
        };
        // Same 0.999 limit Solve uses, so a target inside this reach is always reached.
        l.reach = ((l.low.position - l.up.position).magnitude + (l.foot.position - l.low.position).magnitude) * 0.999f;
        l.restAnkleY = l.foot.position.y - a.transform.position.y; // stored pose = foot flat on the ground
        l.footSide = l.foot.InverseTransformDirection(a.transform.right); // the foot's side-to-side axis, for Solve's pole
        l.restFootRot = Quaternion.Inverse(a.transform.rotation) * l.foot.rotation; // flat foot, relative to the body
        l.restToeY = l.toe.position.y - a.transform.position.y;
        return l;
    }

    // LateUpdate runs after the Animator has written this frame's pose.
    void LateUpdate()
    {
        float dt = Time.deltaTime, rootY = transform.position.y, lowest = float.MaxValue;
        animHipsY = hips.position.y;
        // Walk-cycle clock: how far through the animation we are, in cycles, and how fast that is advancing.
        // Swings are timed in cycles, not seconds, so a swing measured while the walk briefly played slower
        // (speeding up after a flight) still predicts the next one correctly.
        var state = anim.GetCurrentAnimatorStateInfo(0);
        if (state.fullPathHash != stateHash) foreach (var g in legs) g.liftPhase = -1f; // a different animation: old timings don't apply
        else if (dt > 0f && state.normalizedTime > cyclePhase) cycleRate = (state.normalizedTime - cyclePhase) / dt;
        stateHash = state.fullPathHash; cyclePhase = state.normalizedTime;
        Vector3 fwd = transform.forward;
        turnRate = dt > 0f && lastFwd != Vector3.zero ? Vector3.Angle(lastFwd, fwd) * Mathf.Deg2Rad / dt : 0f; lastFwd = fwd;
        for (int i = 0; i < 2; i++)
        {
            var l = legs[i];
            animAnkleY[i] = l.foot.position.y - rootY; animToeY[i] = l.toe.position.y - rootY;
            // Stride warping: pull each foot's forward/back distance from the root in by the stride factor.
            // The slower body then moves exactly as fast as a planted foot moves back, so it stays put.
            // Plus this foot's landing correction (below), which only changes while the foot is in the air.
            l.animPos = animAnkle[i] = l.foot.position;
            animHip[i] = l.up.position; animKnee[i] = l.low.position;
            l.strideShift = fwd * (Vector3.Dot(l.foot.position - transform.position, fwd) * (stride - 1f));
            Vector3 natural = l.strideShift + fwd * l.landShift;

            // Landing in the middle of a step. Every frame a foot is in the air, predict where its middle would
            // come down with no correction: the body keeps moving for the rest of the swing, and the foot lands
            // where the animation puts it relative to the body (both learned from this foot's earlier steps,
            // flat ground included). If that spot is on a gate's step, or on the ground just before the first
            // step, drift the foot so it lands in that step's middle. Re-aiming every frame keeps up with turns
            // and speed changes; the chosen step only changes if the prediction moves well away from it.
            // A correction is never more than half a step, and only changes while the foot is in the air.
            float tol = PlantedLegs * leg;
            bool heelDown = animAnkleY[i] - l.restAnkleY < tol, toeDown = animToeY[i] - l.restToeY < tol;
            bool planted = heelDown || toeDown;
            // The stride warp moves the whole foot by the ankle's distance from the root, so keep the ankle's
            // distance and the ankle-to-middle-of-foot distance apart.
            float animAlong = Vector3.Dot(l.foot.position - transform.position, fwd);
            // The middle of the whole foot (heel to tip of the toes, from the foot mesh), so a centred foot fits its tread.
            StairsFootSensor.Extent(l.parts, Vector3.zero, fwd, out float footBack, out float footFront);
            float animMid = (footBack + footFront) / 2f - Vector3.Dot(l.foot.position, fwd);
            // Only learn from swings made at a steady pace: a step from standing still has a different timing
            // and landing pose, and taught the other foot the wrong values at the start of a walk.
            float hv = Vector3.Dot(body.velocity, fwd);
            bool steady = controller.MoveSpeed > 0f && Mathf.Abs(hv - controller.MoveSpeed) < 0.1f * controller.MoveSpeed;
            if (planted && !l.planted) // touchdown
            {
                if (l.liftPhase >= 0f && l.liftSteady && steady)
                {
                    l.swingPhase = cyclePhase - l.liftPhase;
                    l.strikeAlong = animAlong; l.strikeMid = animMid;
                    l.strikeSide = Vector3.Dot(l.foot.position - transform.position, transform.right); l.sideKnown = true;
                    l.swingSec = Time.time - l.animLiftTime;
                }
            }
            else if (!planted && l.planted) // lift-off
            {
                l.liftPhase = cyclePhase;
                l.liftSteady = steady;
                l.animSwings++; l.animLiftTime = Time.time;
                l.aiming = false;
                l.justLifted = true;
            }
            if (stepPlanner) StepPlanner(l, i, planted, heelDown, toeDown, natural, fwd, rootY, dt);
            else
            {
            if (!planted)
            {
                l.landTarget = 0f;
                // A foot that hasn't finished a swing yet borrows the other foot's timing and landing pose.
                var known = l.swingPhase > 0f ? l : legs[1 - i];
                float remaining = Remaining(l, known);
                if (remaining >= 0f)
                {
                    Vector3 p = PredictLanding(known, fwd, remaining, out l.predBody, out l.predFwd);
                    // Keep the chosen spot unless the prediction drifts well away from it; correct by up to 0.6 of a
                    // spot so a foot that drifted slightly still reaches the middle instead of stopping at the edge.
                    // Steps are measured along the flight, not along the facing: mid-turn the facing swung into line with
                    // the flight and an old gap suddenly counted, re-aiming 48-86 cm mid-swing.
                    if (l.aiming && Mathf.Abs(Vector3.Dot(p - l.aimCentre, l.aimAxis)) > 0.6f * l.aimCell) l.aiming = false;
                    if (!l.aiming && CellCentre(p, out float toCentre, out l.aimCell, out l.aimAxis)) { l.aimCentre = p + l.aimAxis * toCentre; l.aiming = true; }
                    if (l.aiming) l.landTarget = Mathf.Clamp(Vector3.Dot(l.aimCentre - p, fwd), -0.6f * l.aimCell, 0.6f * l.aimCell);
                    if (l.justLifted && ikWeight > 0f && plannedSwings) StartPlan(l, i);
                    if (l.planActive) UpdatePlan(l, i, known, p, fwd, rootY);
                }
                l.justLifted = false;
            }
            if (!planted) l.landShift = Mathf.MoveTowards(l.landShift, l.landTarget, LandShiftLegs * leg * dt);

            // Foot lock. The walk is animated in place, so whenever the body turns, starts or stops differently
            // from the animation, a planted foot gets carried along. While planted, pin the part of the foot on
            // the ground (toes if they are down, else the heel) where it is, as an offset from where the
            // animation would put it; past MaxLockLegs the foot is dragged rather than over-stretching the leg.
            // In the air the offset shrinks to nothing by the predicted touchdown, so each landing starts clean.
            // Steps of its own: if the body gets more than MaxLockLegs away from a pinned foot (a sharp turn), or
            // has stopped with a foot more than SettleLegs out of place, that foot lifts and steps to where the
            // animation puts it, in one swing time, on an arc StepLiftLegs high. Only one foot is ever in the air.
            // A planned swing ends where the plan put the foot: pin it there, as an offset from the animation.
            if (planted && !l.planted && l.planActive)
            {
                Vector3 d = l.lastFinal - (l.foot.position + natural); d.y = 0f;
                l.lockOffset = Vector3.ClampMagnitude(d, MaxLockLegs * leg);
                l.planActive = false;
            }
            // Never longer than one footfall: standing still the walk cycle barely advances, and a settle step timed by
            // it stalled halfway, blocking the other foot's settle step too (feet left 0.7 m apart after stopping).
            float stepTime = Mathf.Min(l.swingPhase > 0f ? l.swingPhase / Mathf.Max(cycleRate, 1e-3f) : FootfallTime, FootfallTime);
            if (planted)
            {
                Vector3 natPoint = (toeDown ? l.toe.position : l.foot.position) + natural;
                if (l.stepping)
                {
                    l.stepT = Mathf.Min(1f, l.stepT + dt / stepTime);
                    Vector3 off = Vector3.Lerp(l.stepFrom, natPoint, Mathf.SmoothStep(0f, 1f, l.stepT)) - natPoint; off.y = 0f;
                    l.lockOffset = off;
                    l.lift = Mathf.Sin(Mathf.PI * l.stepT) * StepLiftLegs * leg;
                    if (l.stepT >= 1f) { l.stepping = false; l.lift = 0f; l.lockOffset = Vector3.zero; l.lockPoint = natPoint; l.lockOnToe = toeDown; }
                }
                else
                {
                    if (!l.planted || toeDown != l.lockOnToe) { l.lockPoint = natPoint + l.lockOffset; l.lockOnToe = toeDown; }
                    Vector3 off = l.lockPoint - natPoint; off.y = 0f;
                    Vector3 v = body.velocity; v.y = 0f;
                    bool still = v.magnitude < 0.05f * walkSpeed;
                    var other = legs[1 - i];
                    if ((off.magnitude > MaxLockLegs * leg || (still && off.magnitude > SettleLegs * leg)) && other.planted && !other.stepping)
                    {
                        l.stepping = true; l.stepT = 0f;
                        off = Vector3.ClampMagnitude(off, MaxLockLegs * leg);
                        l.stepFrom = natPoint + off;
                    }
                    l.lockOffset = Vector3.ClampMagnitude(off, MaxLockLegs * leg);
                    l.lockPoint = natPoint + l.lockOffset;
                    // A foot that landed before its swing's lift had faded (a stop or turn cut the swing short) put it down
                    // here; held, it kept the planted foot up to 2.7 cm in the air until its next swing.
                    l.lift = Mathf.MoveTowards(l.lift, 0f, StepLiftLegs * leg * dt / 0.15f);
                }
            }
            else
            {
                l.stepping = false; // the animation lifted the foot itself: its own swing takes over
                float remaining = Mathf.Max(0f, Remaining(l, l.swingPhase > 0f ? l : legs[1 - i]));
                l.lockOffset = Vector3.MoveTowards(l.lockOffset, Vector3.zero, l.lockOffset.magnitude * dt / Mathf.Max(remaining, dt));
                l.lift = Mathf.MoveTowards(l.lift, 0f, StepLiftLegs * leg * dt / Mathf.Max(remaining, dt));
            }
            } // end of the older layers
            // A foot takes the gate's weight in the air and keeps it until it lifts again. A planted foot still holding
            // weight in the gate's outer 0.35 is eased off by the gate's edge (cutting it there dropped feet 8 cm in a frame).
            // In the air it changes at most 1/WeightFadeTime per second (the small character crossed the fade in 0.2 s
            // and its swinging feet jerked).
            // With the step planner a foot is in the air only while it steps (outside a gate, while the animation swings it).
            bool inAir = stepPlanner && l.w > 0f ? l.spStepping : !planted;
            if (inAir) l.w = Mathf.MoveTowards(l.w, ikWeight, dt / WeightFadeTime);
            l.w = Mathf.Min(l.w, Mathf.Max(ikWeight, Mathf.SmoothStep(0f, 1f, gateT / 0.35f)));
            // Heights have their own weight, which a planted foot takes too: on flat ground it changes nothing, and once
            // the controller steps the root up a step under a foot still planted from before the gate, that foot stays
            // on its ground instead of riding up with the root (up to 18 cm in the air at the first step).
            l.gw = Mathf.Max(l.w, Mathf.Min(Mathf.MoveTowards(l.gw, ikWeight, dt / WeightFadeTime), Mathf.Max(ikWeight, Mathf.SmoothStep(0f, 1f, gateT / 0.35f))));
            // Outside a gate nothing is applied, so nothing is pinned either: enter the next gate with a clean pin.
            if (l.w <= 0f && l.spStepping) spCut++;
            if (l.w <= 0f) { l.spStepping = false; l.spLockSet = false; l.spFromStep = false; l.planActive = false; l.stepping = false; l.stepT = 0f; l.lift = 0f; l.lockOffset = Vector3.zero; l.clear = 0f; l.lastTarget = Vector3.zero; l.floorSet = false; }
            stepping[i] = stepPlanner ? l.spStepping : l.stepping;
            held[i] = stepPlanner && l.w > 0f ? !l.spStepping : planted && !l.stepping;
            stepProgress[i] = l.spStepping ? Mathf.Clamp01(l.spT / l.spDur) : -1f;
            l.planted = planted; this.planted[i] = planted;
            l.shift = natural + l.lockOffset;
            Vector3 ankle = l.foot.position + l.shift, toe = l.toe.position + l.shift;
            if (l.planActive) { ankle = new Vector3(l.planPos.x, l.foot.position.y, l.planPos.z); toe = ankle + (l.toe.position - l.foot.position); }
            // The foot rests on the highest surface under its heel or toes (matters on a step edge).
            float g = Mathf.Max(Ground(ankle, rootY), Ground(toe, rootY));
            float target = float.IsNegativeInfinity(g) ? rootY : Mathf.Clamp(g, rootY - maxOffset, rootY + maxOffset);
            // Smooth the surface height in world space: the controller snaps the root a whole step in one frame,
            // and smoothing an offset from the root would turn every snap into a visible pop.
            // A damped spring, not an exponential ease: an ease starts moving at full speed the moment the surface
            // under the foot changes (a step edge), which the snap sensor measured as jolts; a spring builds speed up.
            if (started) l.groundY = Mathf.SmoothDamp(l.groundY, target, ref l.groundVel, planted ? PlantedSmoothTime : SwingSmoothTime, Mathf.Infinity, dt);
            else { l.groundY = target; l.groundVel = 0f; }
            l.offset = Mathf.Clamp(l.groundY - rootY, -maxOffset, maxOffset);
            lowest = Mathf.Min(lowest, l.groundY);
        }
        // Hips. On flat ground they follow the lower foot's surface, as before. On stairs they follow the stairs
        // averaged over one tread (or one stride, on treads longer than that), which turns the staircase into a smooth
        // ramp: the body rises steadily at stair pace instead of sitting on the lower foot's step and lurching up a
        // whole step at a time (hips rising at up to 1.4 m/s, legs folded up toward the chest to reach the next step).
        // Never higher than the point where each foot's target is still within reach (a swinging foot doesn't have to
        // touch anything, so that limit loosens as the animation lifts the foot). The limit is part of what the spring
        // follows, so the hips ease down to it (applied after the spring, it cut in at up to 3 m/s going down); it is
        // still applied after as a safety net for the spring's lag.
        float reachLimit = float.MaxValue, landingLimit = float.MaxValue, landingIn = 0f;
        for (int i = 0; i < 2; i++)
        {
            var l = legs[i];
            Vector3 hip = l.up.position, target = l.planActive ? l.planPos : l.foot.position + l.shift + Vector3.up * (l.offset + l.lift);
            float h = Vector2.Distance(new Vector2(hip.x, hip.z), new Vector2(target.x, target.z));
            float highest = target.y + Mathf.Sqrt(Mathf.Max(0f, l.reach * l.reach - h * h)) - hip.y;
            // Only for a foot in the air: the animation starts raising the ankle at heel-off, while the foot is still
            // planted, and the hips rose up to 4 cm past what the planted leg could reach (the foot hung in the air).
            if (!l.planted) highest += (Mathf.Max(0f, animAnkleY[i] - l.restAnkleY) + l.lift) * SwingSlack;
            reachLimit = Mathf.Min(reachLimit, highest);
            // Anticipating the landing: during a planned swing the hips also head for the height at which the leg will
            // reach its landing spot, from where the hip will be by then, easing in over the swing. Reacting only to where
            // the foot is now, the room for the hips fell 4-5 cm a frame as the foot dropped onto a lower tread, the
            // spring couldn't follow, and the leg ran out of length (the right heel caught every second step edge).
            // The animation's hips sit about 6 cm higher mid-swing than at touchdown, so the landing estimate uses their
            // height (above the root) at the last touchdown; with the current height it lowered the hips up to 6 cm too far.
            // Only a real touchdown counts: a plan that ended mid-swing (at the turn) left a mid-swing height, 5.5 cm off.
            if (l.planted && !l.wasPlanted || float.IsNaN(hipAtLanding)) hipAtLanding = hip.y - rootY;
            l.wasPlanted = l.planted;
            if (l.planActive && l.planEndSet)
            {
                Vector3 hipThen = hip + (l.predBody - transform.position);
                float hl = Vector2.Distance(new Vector2(hipThen.x, hipThen.z), new Vector2(l.planEnd.x, l.planEnd.z));
                float atLanding = l.planEnd.y + Mathf.Sqrt(Mathf.Max(0f, l.reach * l.reach - hl * hl)) - (rootY + hipAtLanding);
                float a = Mathf.SmoothStep(0f, 1f, (l.planTau - 0.3f) / 0.5f);
                if (a > 0f && atLanding < landingLimit) { landingLimit = atLanding; landingIn = a; }
            }
        }
        float hipTarget = lowest;
        if (gate != null)
        {
            float smooth = SmoothGround(gate, rootY);
            // Going down the body has to be on the lower foot by each landing, so the ramp gives way to it there
            // (the ramp alone kept the hips too high for the landing leg, and the reach limit then dropped them at 3 m/s).
            Vector3 downDir = -gate.UpDirection; downDir.y = 0f;
            float descending = Mathf.SmoothStep(0f, 1f, Vector3.Dot(body.velocity, downDir.normalized) / Mathf.Max(0.5f * walkSpeed * stride, 1e-3f));
            // (Tried: on wide treads, hips on the supporting foot's surface like flat ground. Going up they then rose
            // only once the back foot left the lower tread, folding the front leg: hips 87 cm above the support
            // against 93 with the ramp, knee 24 cm from the hips against 34.)
            if (!float.IsNegativeInfinity(smooth)) hipTarget = Mathf.Lerp(lowest, Mathf.Lerp(smooth, Mathf.Min(smooth, lowest), descending), ikWeight);
            // Going up, the hips ride along with the stairs' slope and the spring only smooths what differs from it. A spring
            // chasing a ramp that keeps rising trails behind it: 3.5 cm on ordinary stairs, half of the crouch that read
            // as "grandpa" (hips 87.6 cm above the higher planted foot against 93.9 on flat). The rise comes from the
            // body's travel up the flight times the slope, not from the ramp's own change: the ramp is an average of 9
            // ground samples, so it climbs in 2-4 cm jumps, which passed straight to the hips (5.8 m/s spikes, leg whips
            // up from 19 to 30). Going down the spring's lag kept the hips higher, which looked right, so it stays there.
            // Only where that ramp actually slopes (between the first and last riser, eased over the ramp's averaging
            // width): on the flat approach inside the gate it lifted the hips 5 cm above their target and the planted
            // foot hung 3-4 cm in the air before the first step.
            if (started) hipGroundY += Vector3.Dot(transform.position - lastBodyPos, gate.UpDirection) * gate.Rise / Mathf.Max(gate.Run, 1e-3f) * ikWeight * (1f - descending) * OnSlope(gate);
        }
        lastBodyPos = transform.position;
        hipTarget = Mathf.Min(hipTarget, rootY + reachLimit);
        if (landingIn > 0f) hipTarget = Mathf.Min(hipTarget, Mathf.Lerp(hipTarget, rootY + landingLimit, landingIn));
        if (started) hipGroundY = Mathf.SmoothDamp(hipGroundY, hipTarget, ref hipVel, HipSmoothTime, Mathf.Infinity, dt);
        else { hipGroundY = hipTarget; hipVel = 0f; }
        started = true;
        // No hard cap after the spring: with the soft reach in Solve a leg can't snap straight, and the cap dropped the
        // hips up to 4.4 cm in one frame when a stop in mid-flight jumped the animation's foot pose.
        float hipOffset = hipGroundY - rootY;
        hipOffset = Mathf.Clamp(hipOffset, -maxOffset, maxOffset);
        // Everything below is scaled by ikWeight, so it fades out by the gate's edge; outside a gate the
        // animated pose is left exactly as it is (the state above keeps updating, ready for the next gate).
        if (ikWeight <= 0f && legs[0].w <= 0f && legs[1].w <= 0f)
        {
            for (int i = 0; i < 2; i++) { for (int k = 0; k < LayerNames.Length; k++) layers[i][k] = Vector3.zero; layers[i][0] = legs[i].animPos; legs[i].lastFinal = legs[i].animPos; atReachLimit[i] = false; }
            return;
        }
        hips.position += Vector3.up * (hipOffset * ikWeight); // moves the whole body, legs included
        // Lean: how fast the body is going up the flight decides how much of the slope's lean applies.
        float leanWant = 0f;
        if (lean && gate != null)
        {
            Vector3 upDir = gate.UpDirection; upDir.y = 0f;
            float slope = Mathf.Atan2(gate.Rise, gate.Run) * Mathf.Rad2Deg;
            float climbing = Mathf.SmoothStep(0f, 1f, Vector3.Dot(body.velocity, upDir.normalized) / Mathf.Max(0.5f * walkSpeed * stride, 1e-3f));
            // Only while a foot is actually stepping up onto a higher step; upright again in between (leaning all the
            // way across a wide, flat tread looked like an old man).
            bool steppingUp = false;
            foreach (var l in legs) if (l.planActive && l.planEnd.y - l.planStart.y > 0.5f * gate.Rise) steppingUp = true;
            leanWant = steppingUp ? LeanPerSlope * slope * climbing : 0f;
        }
        leanDeg = Mathf.SmoothDamp(leanDeg, leanWant, ref leanVel, LeanSmoothTime, Mathf.Infinity, dt);
        if (spine != null) spine.rotation = Quaternion.AngleAxis(leanDeg * ikWeight, transform.right) * spine.rotation;

        // The legs already moved with the hips, so each foot only needs the rest of its offset.
        // shortcut: a straight trailing leg can't always reach the cleared spot as it lifts off, leaving the small
        // character's heel 2-8 mm in a step for 1-3 frames; lowering the hips for it cost more smoothness than it saved.
        for (int i = 0; i < 2; i++)
        {
            var l = legs[i];
            // The layer switches only change what is applied, so every layer keeps its state and can be switched back on.
            Vector3 aimShift = l.shift - l.strideShift - l.lockOffset;
            Vector3 shift = (strideShortening ? l.strideShift : Vector3.zero) + (landingAim ? aimShift : Vector3.zero) + (footPinning ? l.lockOffset : Vector3.zero);
            float up = (groundFollowing ? l.offset : 0f) + (ownSteps ? l.lift : 0f);
            // The hips moved by the body's weight; the foot's own adjustments use the foot's weight.
            Vector3 target = l.foot.position + shift * l.w + Vector3.up * (up * l.gw - hipOffset * ikWeight);
            l.ruleTarget = l.animPos + shift + Vector3.up * up; // where the rules want the foot, before the foot's weight
            if (l.planActive)
            {
                Vector3 pd = l.planPos - l.animPos;
                target = l.foot.position + new Vector3(pd.x * l.w, pd.y * l.gw - hipOffset * ikWeight, pd.z * l.w);
                // Keep the unplanned feet's clearance floor with the foot, so it carries on from where the foot is when
                // the plan hands over at landing (a floor left over from before the swing threw the foot 29 cm up).
                l.floorY = target.y; l.floorVel = 0f; l.floorSet = true; l.clear = 0f;
            }
            // A planned swing already follows the stairs under the whole foot, so it only needs pushing out of
            // whatever it is actually touching; the look-ahead clearance (for unplanned feet) checked the foot at its
            // pointed-down lift-off angle and, with its spring lagging behind a foot dropping onto a lower step, held
            // landing feet up to 27 cm in the air going down.
            Vector3 clear = !clipClearance ? Vector3.zero
                : l.planActive ? StairsFootSensor.PushOut(l.parts, target - l.foot.position, transform, probe)
                : Clearance(l, target, dt, fwd);
            if (l.w <= 0f) clear = Vector3.zero; // rules fully off for this foot (clearance there restarted and popped 1 cm;
            // scaling it by the weight instead let planted feet sink into the top landings)
            // A push comes on at once (anything less leaves the foot inside the step) but goes off on a spring: let go in
            // one frame, a foot held 7 cm back from a riser jumped forward as the ground under it changed (372 m/s²).
            if (clear.sqrMagnitude < l.lastClear.sqrMagnitude) l.clearHold += l.lastClear - clear;
            l.lastClear = clear;
            l.clearHold = l.w > 0f ? Vector3.SmoothDamp(l.clearHold, Vector3.zero, ref l.clearHoldVel, SwingSmoothTime, Mathf.Infinity, dt) : Vector3.zero;
            clear += l.clearHold;
            if (l.clearHold.sqrMagnitude > 1e-8f) clear += StairsFootSensor.PushOut(l.parts, target + clear - l.foot.position, transform, probe); // the held push must not press the foot into something else
            if (stepPlanner && l.w > 0f && clear.sqrMagnitude > 1e-6f) spClearFrames++;
            atReachLimit[i] = (target + clear - l.up.position).magnitude >= l.reach;
            Solve(l, target + clear);
            l.lastFinal = l.foot.position;
            // Where the ankle ended up, split into what each layer contributed (they add up to the final position).
            // Ground following is counted in world height, so the controller snapping the root up a step shows up
            // nowhere: the root's height is taken out of the animation's share and the smoothed ground put back.
            float w = l.w; var L = layers[i];
            float gw = l.gw;
            L[0] = l.animPos - Vector3.up * (gw * rootY);
            L[1] = Vector3.up * (gw * ((groundFollowing && !l.planActive ? l.offset : 0f) + rootY));
            L[2] = strideShortening && !l.planActive ? w * l.strideShift : Vector3.zero;
            L[3] = landingAim && !l.planActive ? w * aimShift : Vector3.zero;
            L[4] = footPinning && !l.planActive ? w * l.lockOffset : Vector3.zero;
            L[5] = Vector3.up * (ownSteps && !l.planActive ? gw * l.lift : 0f);
            L[8] = l.planActive ? Vector3.Scale(l.planPos - l.animPos, new Vector3(w, gw, w)) : Vector3.zero;
            L[6] = clear;
            L[7] = l.foot.position - (target + clear);
        }
        LateUpdateTail();
    }

    // (rule 4 check) counted once a frame
    void LateUpdateTail() { if (stepPlanner && legs[0].spStepping && legs[1].spStepping) spBothAir++; }

    // No clipping: how far to raise a foot whose ankle is about to go to `target` so that no part of it (the
    // sensor's boxes around the foot mesh) is inside a step. The foot's angle is the animation's and Solve keeps it,
    // so the whole foot moves with the ankle. A moving foot also looks ahead along its path: wherever it will need
    // to be higher within the next LookAhead seconds, it starts rising now (on a damped spring, SwingSmoothTime),
    // so it lifts over a step edge instead of popping up at it; and it lowers again no faster than that rate.
    // Seconds for the clearance and ground-following springs to mostly catch up: slow and smooth while a foot swings
    // (where the snap sensor found the jolts), quick once it is planted (so a landed foot settles onto its step
    // instead of hovering while a slow spring catches up).
    const float SwingSmoothTime = 0.06f, PlantedSmoothTime = 0.03f;
    static readonly float[] LookAhead = { 0.05f, 0.1f, 0.15f, 0.2f };
    // Whatever is still inside a step after that (a planted toe against the next riser, a heel on a nosing) is
    // pushed out the shortest way. A swinging foot looks ahead only as far as its landing spot.
    Vector3 Clearance(Leg l, Vector3 target, float dt, Vector3 fwd)
    {
        Vector3 v = dt > 0f && l.lastTarget != Vector3.zero ? (target - l.lastTarget) / dt : Vector3.zero; v.y = 0f;
        l.lastTarget = target;
        Vector3 delta = target - l.foot.position;
        float want = 0f;
        if (!l.planted && v.sqrMagnitude > 1e-6f)
        {
            float room = float.MaxValue;
            if (l.aiming)
            {
                StairsFootSensor.Extent(l.parts, delta, fwd, out float back, out float front);
                room = Mathf.Max(0f, Vector3.Dot(l.aimCentre, fwd) - (back + front) / 2f);
            }
            float along = Vector3.Dot(v, fwd); Vector3 side = v - fwd * along;
            foreach (float t in LookAhead)
            {
                Vector3 ahead = fwd * Mathf.Min(along * t, room) + side * t;
                foreach (var p in l.parts) want = Mathf.Max(want, StairsFootSensor.ClearHeight(p, delta + ahead, transform, maxOffset));
            }
        }
        // The lowest height the ankle may have, in world space (so it doesn't fight ground following, which moves
        // the target itself), eased with a damped spring so the foot's speed never jumps; the foot goes to whichever
        // is higher, that floor or its target.
        float floor = target.y + want;
        if (!l.floorSet) { l.floorY = floor; l.floorVel = 0f; l.floorSet = true; }
        else l.floorY = Mathf.SmoothDamp(l.floorY, floor, ref l.floorVel, l.planted ? PlantedSmoothTime : SwingSmoothTime, Mathf.Infinity, dt);
        l.clear = Mathf.Max(0f, l.floorY - target.y);
        Vector3 lifted = delta + Vector3.up * l.clear;
        return Vector3.up * l.clear + StairsFootSensor.PushOut(l.parts, lifted, transform, probe);
    }

    // Planned swings. At lift-off a swinging foot gets one path for its whole swing, from where it left the ground
    // to its landing spot, instead of piecemeal corrections that each start and stop on their own.
    //  - Timing: in walk-cycle time, from this foot's measured swing length, so the plan ends when the animation lands.
    //  - Across: a minimum-jerk curve (the smooth start-and-stop shape of a reaching hand or foot) from start to end.
    //  - Landing spot: the aimed spot (middle of its cell) if there is one, else where the foot would land anyway;
    //    sideways where the animation lands this foot; height on the surface there. Updated every frame, so it
    //    follows speed changes and turns.
    //  - Up: the animation's own lift, or a smooth arc high enough to carry the whole foot (the sensor's boxes) over
    //    every step on the way, whichever is higher. The arc only ever grows during a swing.
    const float PlanMarginLegs = 0.012f, PlanMaxLiftLegs = 0.4f, PlanSmoothTime = 0.05f, PlanEdgeEase = 0.25f, PlanLookAhead = 0.15f, PlanNoLiftAfter = 0.8f;
    static readonly Vector2[] PlanEdges = new Vector2[8]; // (where along the swing, height change)
    static float MinJerk(float t) => t * t * t * (10f + t * (-15f + 6f * t));

    void StartPlan(Leg l, int i)
    {
        l.planActive = true;
        // From where the rules wanted the foot before the foot's weight: the plan is applied at that weight too, so it
        // starts where the foot really is. (From the foot's real, already weighted position, the weight applied twice;
        // in a gate's blend zone the foot lost most of its offset at lift-off, a 10 cm jump back: 424 m/s².)
        l.planStart = l.ruleTarget;
        l.planA = l.planAVel = 0f; l.planEndSet = false;
        l.planLift0 = Mathf.Max(0f, animAnkleY[i] - l.restAnkleY);
        float rootY = transform.position.y;
        float g = Mathf.Max(Ground(l.planStart, rootY), Ground(l.planStart + transform.forward * l.restFront, rootY));
        l.planStartSurf = float.IsNegativeInfinity(g) ? l.groundY : g;
        l.surfCorr = l.surfCorrVel = 0f; l.lastSurf = l.planStartSurf; l.lastTau = 0f;
        // Whatever the plan's height rule would say at lift-off differs a little from where the foot really is;
        // that difference fades out over the swing so the plan starts exactly where the foot is.
        l.planStartErr = l.planStart.y - (l.planStartSurf + l.restAnkleY + l.planLift0);
        l.planPos = l.planStart;
    }

    void UpdatePlan(Leg l, int i, Leg known, Vector3 predictedMid, Vector3 fwd, float rootY)
    {
        Vector3 end = PlanEnd(l, known, l.aiming ? l.aimCentre : predictedMid, rootY);
        // The spot and the arc height are eased on springs: re-aiming or finding a higher step mid-swing would
        // otherwise move the whole path in one frame (the snap sensor's remaining mid-swing jolts).
        if (!l.planEndSet) { l.planEnd = end; l.planEndVel = Vector3.zero; l.planEndSet = true; }
        else l.planEnd = Vector3.SmoothDamp(l.planEnd, end, ref l.planEndVel, PlanSmoothTime, Mathf.Infinity, Time.deltaTime);
        l.planTau = Mathf.Clamp01((cyclePhase - l.liftPhase) / Mathf.Max(known.swingPhase, 1e-3f));
        PlanPath(l, i, l.planTau, fwd, rootY, false);
    }

    // The ankle's landing spot for a foot whose middle comes down at `mid`: placed beside where the body will be,
    // facing the way it will face, when the foot lands (see PredictLanding); height on the surface there.
    Vector3 PlanEnd(Leg l, Leg known, Vector3 mid, float rootY)
    {
        Vector3 right = Vector3.Cross(Vector3.up, l.predFwd);
        float side = l.sideKnown ? l.strikeSide : known != l && known.sideKnown ? -known.strikeSide : Vector3.Dot(l.foot.position - transform.position, transform.right);
        Vector3 end = mid - l.predFwd * known.strikeMid;
        end += right * (side - Vector3.Dot(end - l.predBody, right));
        Vector3 toeAhead = l.toe.position - l.foot.position; toeAhead.y = 0f;
        float g = Mathf.Max(Ground(end, rootY), Ground(end + toeAhead, rootY));
        end.y = (float.IsNegativeInfinity(g) ? rootY : g) + l.restAnkleY;
        return end;
    }

    // The swing path from planStart to planEnd at progress tau (0-1). own: the step planner times the step itself, so
    // the animation's lift may still be up when the step lands, or already down mid-step: it is faded out by landing
    // and never allowed below a small arc.
    void PlanPath(Leg l, int i, float tau, Vector3 fwd, float rootY, bool own)
    {
        // Height: like flat walking, the foot is the animation's own height above the surface it is over. That
        // surface is the highest point under the whole (flat) foot at each point of the path, eased over each step
        // edge: going up the ease is finished by the time the foot is over the edge (lift, then reach onto the step);
        // going down it starts once the back of the foot has passed the edge (reach out, then drop). People move
        // their feet this way on stairs, and it handles a swing that crosses two steps (going down a Medium flight).
        // (Before: the animation's whole lift stacked on a straight path from the raised heel, with an arc on top to
        // clear the edge; swings peaked 15-25 cm higher than on flat ground and knees came up nearly to the hips.)
        float startSurf = l.planStartSurf, endSurf = l.planEnd.y - l.restAnkleY;
        bool goingUp = endSurf > startSurf;
        Vector3 Flat(float t) => Vector3.LerpUnclamped(l.planStart, l.planEnd, MinJerk(t));
        float Under(float t) // highest surface under the flat foot, at point t of the path (t clamped to the swing)
        {
            if (t <= 0f) return startSurf;
            if (t >= 1f) return endSurf;
            Vector3 q = Flat(t);
            float a = Ground(q + fwd * l.restFront, rootY), b = Ground(q - fwd * l.restBack, rootY), c = Ground(q, rootY);
            float m = Mathf.Max(a, Mathf.Max(b, c));
            return float.IsNegativeInfinity(m) ? Mathf.Lerp(startSurf, endSurf, t) : m;
        }
        // Find where along the path the surface under the foot changes (each step edge, located to 1/320 of the
        // swing by halving), then ease each change in with a min-jerk curve over PlanEdgeEase of the swing: ending at
        // the edge going up, starting there going down. (Averaging a few samples instead made the height move in
        // fifths of a step, 4 cm jumps.)
        int edges = 0;
        float prevU = startSurf, prevT = 0f;
        for (int k = 1; k <= 20 && edges < PlanEdges.Length; k++)
        {
            float t = k / 20f, u = Under(t);
            if (Mathf.Abs(u - prevU) > 0.01f)
            {
                float lo = prevT, hi = t;
                for (int b = 0; b < 4; b++) { float m = (lo + hi) / 2f; if (Mathf.Abs(Under(m) - prevU) > 0.01f) hi = m; else lo = m; }
                PlanEdges[edges++] = new Vector2(hi, u - prevU);
            }
            prevU = u; prevT = t;
        }
        float Surf(float t)
        {
            float y = startSurf;
            for (int e = 0; e < edges; e++)
            {
                // Always within the swing: a drop that started late going down was still unfinished when the animation
                // landed the foot, heel up to 17 cm in the air, and the hips dropped at 3 m/s to let the leg reach.
                float a = Mathf.Clamp(goingUp ? PlanEdges[e].x - PlanEdgeEase : PlanEdges[e].x, 0f, 1f - PlanEdgeEase);
                y += PlanEdges[e].y * MinJerk(Mathf.Clamp01((t - a) / PlanEdgeEase));
            }
            return y;
        }
        Vector3 Base(float t) { Vector3 p = Flat(t); p.y = Surf(t) + l.restAnkleY; return p; }
        // Extra lift, only if the foot (at its planned height, the animation's lift included) would still touch
        // something now or within the next PlanLookAhead of the swing. Checked with the foot's own angle now, which
        // is right over that short a stretch. Eased on a spring both ways, so it starts and stops smoothly.
        // (Before: an arc sized at lift-off for the whole swing, ignoring the animation's lift and taking the larger
        // of the two, and dividing by how little the arc rises near the ends: it sat at its 33 cm cap going down.)
        float animLift = Mathf.Max(0f, animAnkleY[i] - l.restAnkleY);
        if (own) animLift = Mathf.Max(animLift * (1f - Mathf.SmoothStep(0.75f, 1f, tau)), MinArcLegs * leg * Mathf.Sin(Mathf.PI * tau));
        animLift += l.planStartErr * (1f - MinJerk(tau));
        float want = 0f;
        // Not in the last part of the swing: the foot is coming down onto its own tread there, and anything it
        // touches is the next riser in front (a foot longer than a Steep tread), which pushing back fixes, not lifting
        // (lifting landed feet 12 cm up in the air on the Steep flight).
        for (int k = 0; k <= 2; k++)
        {
            float t = Mathf.Min(1f, tau + PlanLookAhead * k / 2f);
            if (t > PlanNoLiftAfter) break;
            Vector3 q = Base(t) + Vector3.up * animLift * (1f - MinJerk(Mathf.InverseLerp(tau, 1f, t))); // lift fades by landing
            foreach (var p in l.parts) want = Mathf.Max(want, StairsFootSensor.ClearHeight(p, q - l.foot.position, transform, maxOffset));
        }
        if (want > 0f) want = Mathf.Min(PlanMaxLiftLegs * leg, want + PlanMarginLegs * leg);
        l.planA = Mathf.SmoothDamp(l.planA, want, ref l.planAVel, PlanSmoothTime, Mathf.Infinity, Time.deltaTime);
        // The path is found afresh every frame, so an input changing mid-swing can move it under the foot (the body
        // turning round in the drill swung the sampled foot off a step: a whole step's drop in one frame, 14 cm,
        // 391 m/s²). Such a jump (the new path against the old one at the same point of the swing) is taken up by a
        // correction that eases out on a spring; the path's own motion passes through untouched (easing all of it
        // made the foot lag behind each step up and hit the riser).
        l.surfCorr += l.lastSurf - Surf(l.lastTau);
        float surfNow = Surf(tau);
        l.lastSurf = surfNow; l.lastTau = tau;
        l.surfCorr = Mathf.SmoothDamp(l.surfCorr, 0f, ref l.surfCorrVel, PlanSmoothTime, Mathf.Infinity, Time.deltaTime);
        l.planPos = Base(tau) + Vector3.up * (l.surfCorr + animLift + l.planA);
    }

    // Step planner (DESIGN-step-planner.md, milestone 1: walk swings only). Inside a gate each foot is either held
    // (planted: the part of the foot on the ground stays exactly where it landed) or stepping (one swing from where it
    // lifted to a spot picked at lift-off, timed by the step itself, always finished). A step starts when the animation
    // lifts the foot, and only while the other foot is held; its target is the landing prediction snapped to the middle
    // of its spot on a tread, refined during the first half of the step (never onto another spot) and fixed after.
    const float MinStepTime = 0.2f, MaxStepTime = 0.6f, DefaultSwingTime = 0.42f, RefineLegs = 1f, MinArcLegs = 0.05f;
    void StepPlanner(Leg l, int i, bool animPlanted, bool heelDown, bool toeDown, Vector3 natural, Vector3 fwd, float rootY, float dt)
    {
        var other = legs[1 - i];
        var known = l.sideKnown ? l : other; // landing pose learned from this foot's steady swings, else the other's
        if (!l.spStepping && !animPlanted && l.spServed != l.animSwings && !other.spStepping && ikWeight > 0f)
        {
            // Start: the swing's learned length in seconds, less whatever of it already went by waiting for the other foot.
            float swing = l.swingSec > 0f ? l.swingSec : other.swingSec > 0f ? other.swingSec : DefaultSwingTime;
            l.spDur = Mathf.Clamp(swing - (Time.time - l.animLiftTime), MinStepTime, MaxStepTime);
            l.spT = 0f; l.spServed = l.animSwings; l.spStepping = true; l.lift = 0f;
            StartPlan(l, i);
            l.planEnd = StepEnd(l, known, fwd, rootY, l.spDur, out l.spMid, out l.spCell, out l.spAxis);
            l.planEndSet = true; l.planEndVel = Vector3.zero;
        }
        if (l.spStepping)
        {
            l.spT += dt;
            float tau = Mathf.Clamp01(l.spT / l.spDur);
            if (tau < 0.5f)
            {
                Vector3 e = StepEnd(l, known, fwd, rootY, l.spDur - l.spT, out Vector3 m, out _, out _);
                bool sameSpot = l.spCell <= 0f || Mathf.Abs(Vector3.Dot(m - l.spMid, l.spAxis)) < 0.5f * l.spCell;
                if (sameSpot) l.planEnd = Vector3.MoveTowards(l.planEnd, e, RefineLegs * leg * dt);
            }
            PlanPath(l, i, tau, fwd, rootY, true);
            if (tau < 1f) return;
            // Touchdown, at the end of the step's own time. Rule 2 check: the whole flat foot over one surface height.
            l.spStepping = false; l.planActive = false; spSteps++;
            Vector3 at = l.planEnd;
            float g0 = Ground(at, rootY), gF = Ground(at + fwd * l.restFront, rootY), gB = Ground(at - fwd * l.restBack, rootY);
            if (gate != null && (Mathf.Abs(gF - g0) > 0.01f || Mathf.Abs(gB - g0) > 0.01f)) spOffTread++;
            l.spLockAnkle = at; l.spFromStep = true; l.spLockSet = false;
        }
        // Held: lock the part of the foot on the ground (the toes while only they are down, else the ankle), measured
        // against where the animation puts that part, so the animation's own heel and toe roll still shows.
        bool useToe = animPlanted && toeDown && !heelDown;
        Vector3 animC = useToe ? l.toe.position : l.foot.position;
        if (!l.spLockSet)
        {
            Vector3 ankle = l.spFromStep ? l.spLockAnkle : l.foot.position + natural;
            l.spLock = ankle + (useToe ? l.toe.position - l.foot.position : Vector3.zero);
            l.spLockSet = true; l.spUseToe = useToe;
        }
        else if (useToe != l.spUseToe) { l.spLock = animC + l.spShift; l.spUseToe = useToe; }
        Vector3 shift = l.spLock - animC; shift.y = 0f;
        l.spShift = shift;
        l.lockOffset = shift - natural; // so the shared code's shift (natural + lockOffset) is exactly this
        // A held foot the animation has already lifted stays down: take the animation's lift back out.
        l.lift = animPlanted ? 0f : -Mathf.Max(0f, animAnkleY[i] - l.restAnkleY);
        l.planActive = false;
    }

    // The step planner's landing spot: the landing prediction, its middle snapped to the middle of its spot on a tread.
    Vector3 StepEnd(Leg l, Leg known, Vector3 fwd, float rootY, float remaining, out Vector3 mid, out float cell, out Vector3 axis)
    {
        Vector3 p = PredictLanding(known, fwd, remaining, out l.predBody, out l.predFwd);
        mid = p;
        if (CellCentre(p, out float toCentre, out cell, out axis)) mid = p + axis * toCentre;
        return PlanEnd(l, known, mid, rootY);
    }

    // Two-bone IK: bend the knee to get the right hip-to-ankle distance, then swing the thigh to aim at the target.
    // The stairs' surface averaged along the flight over one tread (one stride on long treads), at the body: a ramp
    // through the treads' middles. -Infinity if nothing was found under any sample.
    // How much of the stairs' slope the averaged ramp (SmoothGround) has at the body: 0 on the approach and landings,
    // 1 on the flight, linear over the averaging width around the first and last riser.
    float OnSlope(StairsGate g)
    {
        Vector3 dir = g.UpDirection; dir.y = 0f; dir.Normalize();
        float width = Mathf.Max(Mathf.Min(g.Run, 2f * FootfallDistance(g)), 1e-3f);
        float fromBottom = Vector3.Dot(transform.position - g.Bottom, dir), pastLast = Vector3.Dot(transform.position - (g.Top - dir * g.Run), dir);
        return Mathf.Clamp01(fromBottom / width + 0.5f) * Mathf.Clamp01(0.5f - pastLast / width);
    }

    float SmoothGround(StairsGate g, float rootY)
    {
        Vector3 dir = g.UpDirection; dir.y = 0f; dir.Normalize();
        float width = Mathf.Min(g.Run, 2f * FootfallDistance(g));
        float sum = 0f; int n = 0;
        for (int k = 0; k < 9; k++)
        {
            float y = Ground(transform.position + dir * (width * (k / 8f - 0.5f)), rootY);
            if (!float.IsNegativeInfinity(y)) { sum += y; n++; }
        }
        return n > 0 ? sum / n : float.NegativeInfinity;
    }

    // Two-bone leg solve with a pole vector. The knee is placed where the thigh and shin lengths meet, on the side
    // the knee should point to. That side used to be read from the animation's own bend each frame, which doesn't
    // exist when the animated leg is straight (heel strike, push-off): the knee then bent in a random direction,
    // often backwards, and flipped between frames (the leg sensor found every knee flip on such a frame). Now:
    //  - the pole is the foot's heading (knees track over the toes), taken from the foot's side-to-side axis: pointing
    //    the pole along heel-to-toe failed, because at push-off the foot tips past vertical and its toes point
    //    backwards, which bent the knee backwards (1179 frames); the side axis doesn't change when the foot pitches;
    //  - where the animated leg is clearly bent, its own knee direction is kept (it is the clip's style), easing over
    //    to the pole as the animated leg straightens, so there is no switch to snap on;
    //  - an animated knee bent backwards (an over-straightened clip pose) is never followed.
    const float PoleTrustFrom = 0.02f, PoleTrustTo = 0.08f; // animated knee this far off the hip-ankle line, in legs
    const float KneeSmoothTime = 0.05f, SoftReachFrom = 0.97f;
    void Solve(Leg l, Vector3 target)
    {
        Quaternion footRot = l.foot.rotation;
        Vector3 u = l.up.position, k = l.low.position, e = l.foot.position;
        float thigh = (k - u).magnitude, shin = (e - k).magnitude;
        Vector3 toTarget = target - u;
        // Soft reach: past SoftReachFrom of the leg's length the reach eases toward full length instead of stopping at it
        // (soft IK). Near straight, a tiny change of reach is a big change of knee angle: a leg touching full length for
        // one frame at a landing swung its knee 17 deg each way in two frames (a 66k deg/s² whip).
        float full = (thigh + shin) * 0.999f, soft = full * (1f - SoftReachFrom), d = toTarget.magnitude;
        if (d > full - soft) d = full - soft + soft * (1f - Mathf.Exp(-(d - (full - soft)) / soft));
        d = Mathf.Clamp(d, Mathf.Abs(thigh - shin) + 1e-4f, full);
        Vector3 dir = toTarget.sqrMagnitude > 1e-8f ? toTarget.normalized : (e - u).normalized;

        Vector3 pole = Vector3.Cross(footRot * l.footSide, Vector3.up);
        if (pole.sqrMagnitude < 0.1f) pole = transform.forward; // foot rolled on its side: no clear heading
        Vector3 poleDir = Vector3.ProjectOnPlane(pole, dir).normalized;
        Vector3 animBend = Vector3.ProjectOnPlane(k - u, (e - u).normalized);
        float trust = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(PoleTrustFrom * leg, PoleTrustTo * leg, animBend.magnitude));
        animBend = Vector3.ProjectOnPlane(animBend, dir);
        if (Vector3.Dot(animBend, poleDir) <= 0f || animBend.sqrMagnitude < 1e-10f) trust = 0f; // backwards or undefined
        Vector3 bend = trust > 0f ? Vector3.Slerp(poleDir, animBend.normalized, trust) : poleDir;
        if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(transform.forward, dir).normalized;
        // The knee's direction is eased on a short spring: at each lift-off it hands over from the foot's heading to the
        // animation's bend within two frames, a 17 deg sideways flick of the knee (leg whips of 47-57k deg/s² on every
        // step down, against 4k for the animation alone). Kept relative to the body, so turning carries it along (in
        // world space it lagged a 180 deg turn and the knees flipped backwards).
        Vector3 bendLocal = Quaternion.Inverse(transform.rotation) * bend.normalized;
        if (l.bendDir.sqrMagnitude < 0.5f) { l.bendDir = bendLocal; l.bendVel = Vector3.zero; }
        else l.bendDir = Vector3.SmoothDamp(l.bendDir, bendLocal, ref l.bendVel, KneeSmoothTime, Mathf.Infinity, Time.deltaTime).normalized;
        bend = Vector3.ProjectOnPlane(transform.rotation * l.bendDir, dir);
        if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(transform.forward, dir);

        float along = (thigh * thigh - shin * shin + d * d) / (2f * d);
        Vector3 knee = u + dir * along + bend.normalized * Mathf.Sqrt(Mathf.Max(0f, thigh * thigh - along * along));
        l.up.rotation = Quaternion.FromToRotation(k - u, knee - u) * l.up.rotation;
        l.low.rotation = Quaternion.FromToRotation(l.foot.position - l.low.position, u + dir * d - l.low.position) * l.low.rotation;
        l.foot.rotation = footRot; // keep the animated foot angle
    }


    // Where the middle of a swinging foot will come down. The body travels for the rest of the swing
    // at its current speed blending toward the speed it will have then; the foot lands where the animation
    // put it last time, shortened by the stride it will have then. No landing correction included.
    // Seconds until a swinging foot lands, from the swing length (in walk cycles) of `known`; -1 if not known yet.
    float Remaining(Leg l, Leg known)
    {
        if (known.swingPhase <= 0f || l.liftPhase < 0f) return -1f;
        return Mathf.Max(0f, known.swingPhase - (cyclePhase - l.liftPhase)) / Mathf.Max(cycleRate, 1e-3f);
    }

    // The body travels along its velocity, which mid-turn differs from the facing by up to 179 deg (the controller moves
    // in the new direction at once and turns to face it after); the foot lands relative to the heading the body has by
    // then, turning toward its travel at its current turn rate. Walking straight, all three are the facing, as before.
    Vector3 PredictLanding(Leg l, Vector3 fwd, float remaining, out Vector3 bodyThen, out Vector3 headThen)
    {
        // Step the body forward frame by frame, the way Update and the controller will: the stairs blend
        // follows where the body is in a gate, and the controller's speed eases toward the target speed.
        float dt = Mathf.Max(Time.deltaTime, 1e-3f), strideThen = stride;
        Vector3 vel = body.velocity; vel.y = 0f;
        Vector3 dir = vel.magnitude > 0.05f * walkSpeed ? vel.normalized : fwd;
        float v = Vector3.Dot(vel, dir);
        Vector3 pos = transform.position;
        for (float t = 0f; t < remaining; t += dt)
        {
            float blend = SpeedBlend(StairsBlend(gates, pos, out var inside));
            float pace = inside != null ? FootfallDistance(inside) / FootfallTime : walkSpeed;
            strideThen = Mathf.Lerp(1f, pace / walkSpeed, blend);
            v = Mathf.Lerp(v, Mathf.Lerp(input != null && input.sprint ? baseSprint : baseMove, pace, blend), dt * controller.SpeedChangeRate);
            pos += dir * (v * dt);
        }
        bodyThen = pos; headThen = Vector3.RotateTowards(fwd, dir, turnRate * remaining, 0f);
        return pos + headThen * (l.strikeAlong * strideThen + l.strikeMid);
    }

    // Distance along dir from p to the middle of its landing cell, from whichever gate p is in, and the cell's depth.
    // A tread (or the ground cell before the first step) holds FootfallsPerTread cells of equal depth, one per footfall.
    bool CellCentre(Vector3 p, out float toCentre, out float cell, out Vector3 axis)
    {
        toCentre = cell = 0f; axis = Vector3.zero;
        foreach (var g in gates)
            if (g.StepCount > 0 && g.Contains(p) && g.StepCentre(p, out Vector3 centre))
            {
                int n = FootfallsPerTread(g.Run, g.Rise, leg);
                cell = g.Run / n;
                Vector3 up = g.UpDirection;
                float u = Vector3.Dot(p - centre, up) + g.Run / 2f;             // 0 at the tread's low edge
                int k = Mathf.Clamp(Mathf.FloorToInt(u / cell), 0, n - 1);
                Vector3 cellCentre = centre + up * ((k + 0.5f) * cell - g.Run / 2f);
                toCentre = Vector3.Dot(cellCentre - p, up); axis = up;
                return true;
            }
        return false;
    }

    // Surface height under a point, searching from twice the largest foot offset above the root (1 m);
    // layer 1 = Default (the stairs, not the character).
    float Ground(Vector3 p, float rootY)
    {
        // In a gate, a point just past the side of the steps reads the steps beside it: the step is treated as
        // extending under a foot that has stepped past the edge (walking 0.62 m off-centre on 1.2 m stairs left the
        // outer foot over nothing, and its swings and landings snapped 35 times).
        foreach (var g in gates)
            if (g.StepCount > 0 && g.Contains(p))
            {
                Vector3 q = g.transform.InverseTransformPoint(p);
                q.x = Mathf.Clamp(q.x, -0.45f * g.size.x, 0.45f * g.size.x);
                p = g.transform.TransformPoint(q);
                break;
            }
        return Physics.Raycast(new Vector3(p.x, rootY + 2f * maxOffset, p.z), Vector3.down, out var hit, 4f * maxOffset, 1, QueryTriggerInteraction.Ignore) ? hit.point.y : float.NegativeInfinity;
    }
}
