# Natural stair walking

A Unity script that makes a walking character's feet land on each stair and moves the hips to match. Foot slide on the stairs dropped from 31.5 cm to 1.0 cm, and walking off the stairs is left untouched.

![Before and after: the stock character slides on the stairs; with the script, each foot lands on a step](docs/before-after.gif)

Write-up: [Feet that land on the step](https://sethgroves.dev/posts/natural-stair-walking)

## How it works

- A **gate** (an invisible box) sits around each flight of stairs. It measures the step height and depth and passes them to the character. The rules fade in and out at its edges.
- **`StairsFootIK`** runs after the stock walk animation each frame. It plans where each foot lands, lifts the swinging foot over the step edge, pins planted feet, and lowers or raises the hips so the legs can reach.
- **Sensors and a run recorder** record every frame of scripted runs to CSV and count snaps, leg whips and clips. Every change was kept or reverted based on those numbers.

## Try it

1. Open the project in **Unity 6000.7** (URP; uses the Starter Assets third-person controller).
2. Open `Assets/Stairs/Scenes/StairsSideBySide.unity` and press Play.
3. Click the Game view, walk with **WASD**, look with the mouse, and press **Tab** to switch between the character with the stair rules and the stock one.

## Measuring tools

| Where | What |
|---|---|
| `Stairs/` menu | Rebuild the test scenes, record scripted before/after runs, replay a hand-played run, test the demo switch |
| `Assets/Stairs/Scripts/Stairs*Sensor.cs`, `StairsRun.cs` | Per-frame recording and glitch detection |
| `Tools/run.sh` | Compile, record a demo run, print the in-gate snaps, whips and clips |
| `Tools/float.py`, `posture.py`, `m1.py`, `compare_runs.py` | Analyze or compare recorded runs |

Recorded runs go to `measurements/`, which is not committed.

## Status

Version 1, built on 12/10/2026. It works well on ordinary staircases; other step sizes and body heights work but are rougher. Next: fitting many step types and heights cleanly using what each gate measures.
