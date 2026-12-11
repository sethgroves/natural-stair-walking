# Stairs: design (version 1)

**Status:** 2026-12-10. This is the master design. It replaces piecemeal fixes with a section-by-section plan: keep what works, rebuild what is cluttered.
**Scope of version 1:**
- the Starter Assets character, at normal size;
- ordinary to steep stairs, from 7 to 41 degrees.

Variable step heights and variable body sizes are parked for a later version. The code already measures everything in leg lengths, so nothing here closes that door.
**Detail documents:** `DESIGN-step-planner.md` gives the full footprint model, which this design adopts for the feet.

## Goal

Walking up and down stairs should look like the character's own walk, slowed to the stairs, with every footfall landing on a tread and nothing sliding, popping or clipping. All of it comes from rules, not from stair clips. Outside the stairs, nothing changes.

## Lessons so far (each one measured)

1. **Layers that share a foot fight each other.** Up to six corrections move one foot: pinning, dragging, own steps, landing aim, planned swings, clearance. Every new situation (stop, restart, turn) broke a different layer, and fixing one moved the glitch to another. The stop and turnaround drills show it: they have 13 snaps and 19 leg whips, against 6 and 19 on the whole rest of the course.
2. **The walk clock is not a timer.** The animation's clock nearly stops when the character stands (about 0.2 cycles per second). Anything timed by it stalls: settle steps (fixed with a time limit in seconds), and swings that were cut short at a stop and left a foot pinned mid-air.
3. **A hold measured against the animation is not a hold.** Milestone 1 of the step planner held feet as offsets from the animation's foot, and they slid 12 to 14 cm per plant. A planted foot must be a fixed point in the world.
4. **Keep the animation's rhythm.** Slowing the animation on stairs made the legs lag and the transitions at the gate edges stretch. Restoring the cadence fixed it: at the exits it went from 0.52 back to 1.01.
5. **Wide treads should behave like flat ground for the steps, but not for the hips.** Longer, normal steps on wide treads fixed the "old man" shuffle. Hips that followed the supporting foot, like on flat ground, folded the front leg going up. The smoothed ramp stays.
6. **Lean only while stepping up.** A lean that stays on across flat treads looked old. Lean that follows the step up is fine.
7. **Measure before fixing.** Twice, a confident explanation was wrong: the "54 cm anim swing" was body rotation, and the held-foot slide was not the body walking away. Splitting the numbers by phase found the real cause both times.

## Research (what professionals do)

- **Johansen's semi-procedural locomotion (2009), built on by Valve for Half-Life: Alyx (2021):**
  - each foot has a previous and a next footprint;
  - the planted foot *is* its footprint;
  - the swing replays the clip's own foot path, analysed once, between any two footprints;
  - the next footprint is predicted from the body's travel and turn, updated until touchdown, and grounded with heel and toe raycasts;
  - a single "footbase" handles heel and toe together.

  Valve slowed characters on slopes and sharp turns by scaling the body's motion, with no foot sliding, and only switched clips while a foot was on the ground.
- **Unreal's Lyra:** speeding up, slowing down or stretching the walk by more than about 15 to 20 percent looks worse than a little foot sliding.
- **Shipped games** mostly use dedicated stair clips. Paralives had to make versions for several character heights. Assassin's Creed III reportedly spent most of three years on foot placement. Nobody claims perfect stairs.
- **Biomechanics:** people lean the trunk forward continuously while climbing stairs, far more than in level walking (Krebs et al., 1992, cited by Livingston and colleagues). Shorter people lean more. Going down, the trunk stays nearly upright. A forward lean going up is realistic; the question is how much, and what else makes it read as old.

## The system, section by section

| Section | What it does | Verdict |
|---|---|---|
| Gates and weights | A box per flight. The rules fade in over the approach and are exactly off at the edge. | **Keep.** |
| Pace and stride | Slows the body so each footfall lands one tread on. The stride is warped to match, and a nudge keeps the body in step. | **Keep.** Check the walk pace constant (see Open questions). |
| Cadence | Keeps the walk animation at full rhythm in gates (lesson 4). | **Keep.** |
| Turn speed | Turns are three times slower in gates. | **Keep.** Hand test still pending. |
| Landing spots | Each tread holds one or more foot spots; landings aim at their middles. | **Keep.** These become footprint targets. |
| Prediction | Where the body and its heading will be at landing (velocity, turn). | **Keep.** It matches Johansen's prediction. |
| **Feet** | Pinning, dragging, own steps, landing aim, planned swing and the plan-end handover. | **Rebuild** as footprints and footbase (below). |
| Clearance | Pushes feet out of steps. | **Keep as a safety net only.** Count how often it fires; the target is 0. |
| Hips | A smoothed ramp along the flight, plus the reach limit. | **Polish** (Posture, below). |
| Lean | The spine pitches forward while a foot steps up. | **Polish** (Posture, below). |
| Knee solve | Two-bone solve with a pole along the foot's heading. No backward knees. | **Keep.** |
| Sensors and course | Snaps, whips, clips and slide, measured on a scripted course with drills. | **Keep.** Add the footprint rules to the summary. |

## Feet: the rebuilt foundation

This is the footprint model from `DESIGN-step-planner.md`, without the parts that are only needed for other body sizes:
- **Planted:** the foot's footbase lies on its footprint, a fixed world spot. The animation only tilts it, about the heel at heel strike and about the toes at push-off. **0 cm slide by construction.**
- **Swing:** from the previous footprint to the next.
  - **Path:** the existing edge-aware path (lift before a step edge going up, drop after it going down), with the animation's own lift on top.
  - **Progress:** follows the walk clip, but never slower than a normal-pace swing. That means a swing can't stall at a stop and is never cut short (lesson 2).
- **Next footprint:** predicted every frame of the swing, snapped to its foot spot so the whole foot fits on the tread, and allowed to move within that spot but never to another tread.
- **Steps of our own** (stops, turns on the spot, over-stretch): the same swing with a fixed duration, only while the other foot is planted.
- **Deleted:** pin offsets and dragging, straight-line own steps, landing-aim drift, the plan-end handover, `Remaining()`, and milestone 1's hold.

The clip analysis already in the project (`StairsClipAnalysis.cs`) can supply the swing path and timings later. Version 1 can start with what we have.

## Posture

**What the numbers say.** The latest run (14:54) matches the run where you said posture looked better (13:33) to within 1 cm of hip height and 0.3° of lean. So this is not a code regression. On the ordinary flight (18 cm risers, 28 cm treads), the one in the demo, going up:
- **Lean:** 7.6 to 8° forward, on 100 percent of the time, because every step there goes up a riser.
- **Hips:** 87.6 cm above the supporting foot, against 93.9 cm on flat ground. That's a 6 cm crouch.
- **Steps:** short and quick. About 0.27 m per footfall at the walk's full rhythm, while the body moves at about 0.6 m/s, a third of the walk's pace. That is far outside Lyra's 15 to 20 percent rule, and it reads as a shuffle.

Going down, the lean is 0° and the hips are 92 to 93 cm, close to flat.

**Likely reasons it reads as "grandpa":** the crouch and the quick shuffle, more than the lean itself, since real people do lean forward going up. That needs your eye to confirm.

**Targets for version 1:**
1. **Hips:** on stairs going up, no lower than about 2 to 3 cm below flat. The stance leg should straighten under the body as it would on a step.
2. **Lean:** keep it while stepping up, but cap it lower on ordinary stairs. Pitch at the hips and lower spine, not as one bend, so the chest stays open.
3. **Rhythm:** on stairs, let the cadence drop toward the stair pace, within Lyra's limit, so the steps look deliberate rather than quick. This interacts with lesson 4 and must be measured at the gate edges.

## Rules checked on every run

1. A planted foot moves **0 cm** (on the sole's contact point).
2. Every landing puts the **whole foot on one tread**, clear of the step's nose.
3. **No swing is cut short.**
4. **One foot in the air** at a time, at walking pace and slower.
5. **Clearance fires rarely**: counted, with a target of 0.
6. **Nothing changes outside the gates.**
7. **Posture:** hips going up within 3 cm of flat; lean within its cap; upright going down.

## Polish order

1. **Posture**, which shows in every recording. Confirm with you which part reads as old (crouch, lean or rhythm), then change one thing at a time and measure.
2. **Feet foundation**: footprints and footbase replace the foot layers, behind the existing `stepPlanner` switch. Check rules 1 to 4 on the course and the drills.
3. **Stops and turns**: steps of our own through the same planner. Check rules 1 to 5 on the drills.
4. **Hand test**, then delete the old foot layers.

## Open questions

- **Walk pace constant.** The clip analysis measured a planted foot moving back at 1.78 m/s; `WalkSpeedLegs` assumes 2.0. If 1.78 is right, stride matching on stairs is about 11 percent off.
- **Stopping with a foot in the air.** The swing still finishes, so the character may take half a step more than the animation. That's realistic, but you should judge it.
- **Very short treads.** On the steep flight, a whole foot may not fit on some treads. The fallback is to land toes first on the nearest one.
