# Stairs: step planner (design)

> The master design is now `DESIGN.md`. This document is the detail for its feet section; its clip analysis and per-body-size parts are parked for a later version.

**Status:** revised 2026-12-10, after milestone 1 and research into how shipped games do it. The first version of this design is in DEVLOG.md ("step-planner design written").
**Replaces:** the separate foot layers in `StairsFootIK.cs`: foot pinning and dragging, the script's own steps, landing aim, and the plan-end handover. It also replaces milestone 1's hold.
**Based on:**
- Rune Skovbo Johansen, *Automated Semi-Procedural Animation for Character Locomotion* (master's thesis, 2009).
- Valve, *The Right Foot in the Wrong Place: Character Locomotion in Half-Life: Alyx* (SIGGRAPH 2021 talk), which built on Johansen's work.

## Why

The old system has up to six layers moving the same foot, each built for one situation:

- pinning;
- the script's own steps;
- planned swings;
- landing aim;
- clip clearance;
- ground following.

Each new situation (stopping, restarting, turning) broke a different layer.

Milestone 1 put each foot in one of two states, held or stepping, with one owner. That part worked: both feet were never in the air at once. But its held feet still slid 12 to 14 cm per plant, almost all of it while the animation itself had the foot down. The hold was an offset from where the animation puts the foot, switching between locking the toes and locking the ankle, and scaled by the gate weight. In other words, it was still a correction on top of the animation, not a fixed point in the world.

The professional answer, from Johansen and Valve, is to turn this around. **A planted foot is its footprint**: a fixed spot in the world. The animation only supplies the *shape and timing* of the movement between footprints, measured from the clip once.

## The idea in one paragraph

Inside a gate, each foot always has a **previous footprint** (where it stands, or where it lifted from) and, while it swings, a **next footprint** (where it will land).
- **Planted:** the sole lies on its footprint, which never moves.
- **Swinging:** the foot replays the walk clip's own swing path, stretched from the previous footprint to the next.
- **Where footprints come from:** the next footprint is predicted from the body's travel and turn, then snapped so the whole foot fits on one tread.
- **What the clip provides:** the clip's timings (when each foot lifts and lands) and its swing path are measured once at startup on this character's own bones, so every body size and rig gets its own numbers.

The parts that make it work for any staircase are ours: footprints fitted to treads, gates, the hip ramp, and the body's pace set so steps fit.

## Rules (each one is measured on every run)

1. A planted footprint moves **0 cm** until the foot lifts. Measured on the sole's contact point, not the ankle.
2. Every step lands with the **whole foot on one tread**: heel and toes on it, and clear of the step's nose.
3. **No step is cut short.** A swing ends only by reaching its footprint.
4. **Only one foot is in the air** at a time (at walking pace and slower).
5. Clip clearance is a **safety net**, not a mover. The number of frames it acts on is reported, and the target is 0.
6. Outside the gates, nothing changes (a standing rule).

## How it works

### 1. Clip analysis (once, at startup)

Sample the walk clip over one cycle, at about 60 points, on this character. For each foot, record:
- **Lift-off and landing:** the fractions of the cycle at which the foot leaves and reaches the ground. Found from the foot's lowest point and its speed relative to the body, so there's no fixed 2 cm threshold.
- **Landing offset:** where the footbase sits relative to the body at landing (forward, sideways), as a fraction of leg length.
- **Swing path:** for every sample in the swing, three values:
  - progress, from 0 at lift-off to 1 at landing, along the line between the two footprints;
  - the sideways offset from that line;
  - the lift above the ground.

  Offsets are stored as fractions of leg length.
- **Foot pitch:** the foot's tilt over the cycle (heel strike, toe-off), and which end of the sole is the pivot at each moment.

Every distance is a fraction of this character's leg, so a smaller body or another rig measures its own values. The run summary prints the analysis for each size.

### 2. Footbase

The **footbase** is the sole as a flat line from heel to toes, the length of the foot. It treats heel and toes as one constraint, so there's no switching between locking the toes and locking the ankle.
- **Planted:** the footbase lies on the footprint. The animation's pitch tilts the foot about the heel at heel strike and about the toes at push-off. Both pivots are points of the fixed footprint, so neither one slides.
- **The ankle:** found from the footbase, the pivot and the pitch, then given to the existing knee solve.

### 3. Footprints

**Previous footprint.** Set at touchdown, and fixed until the next lift-off.

**Next footprint.** Predicted every frame during the swing:
1. **Time to landing:** from the clip analysis, the time from the current point in the cycle to this foot's landing, divided by the walk's cycle rate.
2. **Travel:** where the body will be by then, from its actual velocity. The pace is stepped through the gate the same way Update will step it, as today.
3. **Heading at landing:** the facing, turned toward the direction of travel at the current turn rate.
4. **Footprint:** the predicted body position, plus the analysed landing offset rotated to that heading.
5. **Tread:** snapped along the flight's axis to the middle of its foot spot on a tread. The whole footbase must fit, clear of the nose. It's then grounded with a heel raycast and a toe raycast.

The prediction updates until touchdown, smoothed more strongly as landing gets closer (Johansen). It may move within its foot spot but **never to another tread**.

### 4. Swinging

- **Progress** follows the clip's own swing timing, so the feet stay in step with the animation.
- **Never stalls:** progress always advances at least as fast as the analysed swing would at normal walking pace. When the walk clock stalls (stopping), the swing still finishes on time. This was a cause of milestone 1's feet stuck mid-air and its cut-short steps.
- **Path:** between the two footprints, the analysed path:
  - forward along the line by its progress value;
  - sideways by its offset;
  - up by the clip's lift.
- **Over step edges:** the lift is measured above the highest surface under the footbase, eased over each step edge. This reuses the existing edge-aware height rule, so the foot lifts before an edge going up and drops after it going down. A clearance check adds height only where the foot would still touch a step.

### 5. Touchdown

When progress reaches 1, the next footprint becomes the previous one and the foot is planted. If the animation's foot is already down, nothing changes. If it isn't yet, the foot is still planted (rule 3, and rule 1 from then on).

### 6. Steps of our own (stops and turns)

Valve had stop clips, in-place step clips and motion matching. We only have idle, walk and run. When the body stands or turns on the spot, the walk clock crawls (about 0.2 cycles per second), so the clip can't time a step.
- **When:** a foot takes a step of its own when its footprint is too far from where the analysed landing offset puts it. That happens in a turn, after a stop, or near full stretch.
- **How:** only while the other foot is planted, using the same analysed swing path and a fixed duration (the analysed swing time at normal walking pace).

## What stays

- The gates and the gate weight. The whole system fades in and out with it.
- Ground detection, including the step extended under a foot past the side edge.
- Foot spots per tread, the hip ramp and its reach limit, the lean, the knee direction solve.
- The body's pace set so footfalls fit the treads (stride and nudge). Valve does the same by scaling root motion.
- Today's verified fixes: the cadence fix, slower turns in gates, and the three-direction landing prediction.

## What goes

- Pin offset and dragging. Milestone 1's held-foot offset and its toe/ankle switching.
- The straight-line own steps, the landing-aim drift, the plan-end pin handover.
- The live "planted" test with its 2 cm threshold, and the learned `swingSec`, `strikeAlong` and `strikeMid` (all replaced by the clip analysis).
- The min-jerk swing shape and the arc on top of it (replaced by the analysed path).

## How we build it

Everything stays behind the `stepPlanner` switch. The old layers run unchanged when it is off. Every milestone is checked on the same course, at both character sizes, against the old system.

1. **Milestone 1 (done, 2026-12-10).** Held and stepping states, walk swings only, self-timed.
   - **Result:** both feet were never in the air at once (rule 4 met). The small character landed no steps off a single tread (rule 2 met for that size).
   - **Not met:** held feet slid 9 cm on average (rule 1), 6 to 7 steps were cut short at gate exits (rule 3), and snaps were higher than the old system's.
   - **Lesson:** a hold measured against the animation is not a fixed point.
2. **Milestone 2: clip analysis.**
   - **Build:** analyse the walk clip at startup and print its timings and landing offsets for both sizes.
   - **Check:**
     - the analysed lift-off-to-landing time against the swing times measured on the course (about 0.4 s);
     - the small size's distances in leg lengths should equal the normal size's.
3. **Milestone 3: footprints and footbase.**
   - **Build:** replace the hold. Swings keep milestone 1's path for now, but use the never-stalls progress rule.
   - **Check:** rule 1 at 0 cm, rule 3 at 0 cut short, and rule 2.
4. **Milestone 4: the analysed swing path.**
   - **Build:** replace the min-jerk path.
   - **Check:** snaps, whips and the clearance count against the old system, plus your eye on the shape.
5. **Milestone 5: steps of our own for stops and turns.**
   - **Check:** rules 1 to 5 on the drills.
6. **Milestone 6.** You hand-test both versions with the switch. When the new one wins, delete the old layers.

## Risks and open questions

- **Getting the walk clip.** Starter Assets plays idle, walk and run from one blend tree. The analysis needs the walk clip itself, either found in the controller or sampled with the blend held at walking pace.
  - Sampling poses the character, so the analysis must run before the first frame and restore the pose.
  - If finding the clip by name is fragile, fall back to recording one steady cycle at the start of play.
- **Pace far below the clip's.** Unreal's Lyra team puts the limit for changing play rate or stride at about 15 to 20 percent; beyond it, the motion looks worse than a little foot sliding. On stairs the body moves much slower than the walk clip's 2 m/s, while the clip keeps its full cadence. The footprint model removes the sliding, but the legs may look busy for the distance covered. Judge it by eye in milestone 4; if needed, let the cadence slow on stairs.
- **Stopping with a foot in the air.** The swing still finishes, so the character may take half a step more than the animation. That's realistic, but you should judge it.
- **Very short treads.** A step whose whole foot can't fit on any tread needs a fallback: land toes-first on the nearest tread. Milestone 3 will show whether this happens on the current flights.
- **No source claims perfect stairs.** Assassin's Creed III reportedly spent most of three years on foot placement, and Paralives made stair clips for several heights. Fitting footprints to treads for any body has no published reference to copy, so it has to be proven by the rule checks.
