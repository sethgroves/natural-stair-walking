using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Builds the stair test scene from plain cubes with exact, known sizes, so every
// foot-height error can be measured against a number instead of eyeballed.
public static class BuildStairsScene
{
    const float Width = 1.2f, Landing = 3f;
    // One continuous climb along +z, least steep first. Between flights is a flat platform as deep as the
    // top landing (Landing), so the character walks a few steps between variations. Name, rise, run, step count.
    static readonly (string name, float rise, float run, int steps)[] Flights =
    {
        ("Long", 0.18f, 1.40f, 5),   // 20% of the ordinary stairs' slope: 1.4 m treads, 7 degrees
        ("Medium", 0.18f, 0.50f, 6), // halfway in angle between Long and Stairs: 0.5 m treads, 20 degrees
        ("Stairs", 0.18f, 0.28f, 8), // ordinary stairs, 33 degrees
        ("Steep", 0.21f, 0.24f, 7),  // steep stairs, 41 degrees (the controller can't climb steps over 25 cm)
    };
    const string ScenePath = "Assets/Stairs/Scenes/StairsTest.unity";
    const string CharacterPath = "Assets/Starter Assets/Runtime/ThirdPersonController/Prefabs/PlayerArmature.prefab";

    // Where each flight's first step starts (z) and the height it starts from (y).
    static (float z0, float y0)[] Layout()
    {
        var at = new (float, float)[Flights.Length];
        float z = 0f, y = 0f;
        for (int i = 0; i < Flights.Length; i++)
        {
            at[i] = (z, y);
            z += Flights[i].steps * Flights[i].run + Landing;
            y += Flights[i].steps * Flights[i].rise;
        }
        return at;
    }

    [MenuItem("Stairs/Rebuild Test Scene")]
    public static void Build()
    {
        // Never silently overwrite a scene that might be open with unsaved edits.
        if (!Application.isBatchMode && File.Exists(ScenePath) &&
            !EditorUtility.DisplayDialog("Rebuild stairs scene?", ScenePath + " will be overwritten. Save your work first.", "Overwrite", "Cancel"))
            return;

        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        var at = Layout();
        var last = Flights[^1];
        float length = at[^1].z0 + last.steps * last.run + Landing, height = at[^1].y0 + last.steps * last.rise;
        // Everything outside a gate has no stair rules acting on it, so it is white.
        Block("Ground", new Vector3(0, -0.05f, length / 2), new Vector3(10, 0.1f, length + 10), null, NoGate());
        var gates = new StairsGate[Flights.Length];
        for (int i = 0; i < Flights.Length; i++) gates[i] = BuildFlight(Flights[i], at[i].z0, at[i].y0, FlightColour(i),
            i + 1 < Flights.Length ? Colour(Flights[i + 1].name, FlightColour(i + 1)) : null);

        // Side view of the whole climb.
        var cam = GameObject.Find("Main Camera").transform;
        cam.position = new Vector3(18f, height + 4f, length / 2);
        cam.LookAt(new Vector3(0f, height / 2, length / 2));

        // Test character on flat ground 1.5 m before the first step, facing up the stairs (+z).
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPath);
        if (prefab == null) throw new System.Exception("[Stairs] character prefab not found at " + CharacterPath);
        var player = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        player.transform.SetPositionAndRotation(new Vector3(0, 0, -1.5f), Quaternion.identity);

        Physics.SyncTransforms();
        for (int i = 0; i < Flights.Length; i++) { Check(Flights[i], at[i].z0, at[i].y0); CheckGate(gates[i], Flights[i], at[i].z0); }
        LogBones(player.GetComponent<Animator>());

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        AssetDatabase.SaveAssets();
        if (!EditorSceneManager.SaveScene(scene, ScenePath))
            throw new System.Exception("[Stairs] failed to save " + ScenePath);
        Debug.Log($"[Stairs] saved {ScenePath}: {Flights.Length} flights in one climb, {length:0.00} m long, {height:0.00} m high");
    }

    // Side-by-side demo, mirror-symmetric about x = 0 for before/after recordings. Each side: an ordinary staircase
    // (18 cm risers, 28 cm treads, 10 steps). Left side lime green: its stairs have a gate, with lime start and end
    // frames. Right side grey: no gate. Two
    // characters: the left one gets the stair rules (the current StairsFootIK layers) when Play starts, the right one is
    // stock. Tab switches which one you control (StairsDemoSwitcher). Saved as its own scene; the test scene is untouched
    // (reopen it with Stairs/Open Test Scene before recording runs).
    const string DemoPath = "Assets/Stairs/Scenes/StairsSideBySide.unity";
    [MenuItem("Stairs/Build Side-by-Side Demo")]
    public static void BuildDemo()
    {
        if (EditorApplication.isPlaying) throw new System.Exception("[Stairs] leave Play mode first");
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (!Application.isBatchMode && File.Exists(DemoPath) &&
            !EditorUtility.DisplayDialog("Rebuild demo scene?", DemoPath + " will be overwritten.", "Overwrite", "Cancel"))
            return;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        const float rise = 0.18f, run = 0.28f; const int steps = 10;
        float length = steps * run + Landing, height = steps * rise;
        Block("Ground", new Vector3(0, -0.05f, length / 2), new Vector3(20, 0.1f, length + 16), null, NoGate());

        // Each flight is built (and checked) at x = 0, then moved to its place.
        Color lime = new(0.55f, 0.9f, 0.15f), grey = new(0.6f, 0.6f, 0.65f);
        var ruled = (name: "GatedStairs", rise, run, steps);
        var gate = BuildFlight(ruled, 0f, 0f, lime, null);
        Physics.SyncTransforms(); Check(ruled, 0f, 0f); CheckGate(gate, ruled, 0f);
        gate.transform.parent.position = new Vector3(-2.5f, 0, 0);
        Physics.SyncTransforms();
        var plain = (name: "PlainStairs", rise, run, steps);
        var noGate = BuildFlight(plain, 0f, 0f, grey, null);
        Object.DestroyImmediate(noGate.gameObject); // its frames go with it: these stairs have no gate
        Physics.SyncTransforms(); Check(plain, 0f, 0f);
        GameObject.Find("PlainStairs").transform.position = new Vector3(2.5f, 0, 0);

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPath);
        if (prefab == null) throw new System.Exception("[Stairs] character prefab not found at " + CharacterPath);
        var a = (GameObject)PrefabUtility.InstantiatePrefab(prefab); a.name = "Character_WithStairRules";
        a.transform.SetPositionAndRotation(new Vector3(-2.5f, 0, -4f), Quaternion.identity);
        var b = (GameObject)PrefabUtility.InstantiatePrefab(prefab); b.name = "Character_Stock";
        b.transform.SetPositionAndRotation(new Vector3(2.5f, 0, -4f), Quaternion.identity);
        var sw = new GameObject("DemoSwitcher").AddComponent<StairsDemoSwitcher>();
        sw.withRules = a; sw.stock = b;

        var cam = GameObject.Find("Main Camera").transform; // overview in the editor; in Play the follow camera takes over
        cam.position = new Vector3(0f, height + 4f, -9f);
        cam.LookAt(new Vector3(0f, height / 2, length / 2 - 1f));

        Physics.SyncTransforms();
        // Mirror check: every block on the left has a twin on the right at -x, same size. The gate's frames and its painted
        // approach are the one intended difference; the characters are left out (their pose isn't mirror-exact).
        var all = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
        foreach (var r in all)
        {
            var c = r.bounds.center;
            if (c.x >= -0.01f || r.name == "Ground" || r.GetComponentInParent<StairsGate>() != null || r.GetComponentInParent<Animator>() != null) continue;
            bool twin = false;
            foreach (var o in all) if ((o.bounds.center - new Vector3(-c.x, c.y, c.z)).magnitude < 0.001f && (o.bounds.size - r.bounds.size).magnitude < 0.001f) { twin = true; break; }
            if (!twin) throw new System.Exception($"[Stairs] {r.name} at x {c.x:0.000} has no mirror twin on the right");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(DemoPath));
        AssetDatabase.SaveAssets();
        if (!EditorSceneManager.SaveScene(scene, DemoPath)) throw new System.Exception("[Stairs] failed to save " + DemoPath);
        Debug.Log($"[Stairs] saved {DemoPath}: mirror-symmetric; lime gated stairs at x -2.5, grey plain stairs at 2.5, each {height:0.00} m high");
    }

    static Material NoGate() => Colour("NoGate", new Color(0.95f, 0.95f, 0.95f));

    // Flights are coloured from green (least steep) to red (steepest).
    static Color FlightColour(int i) => Color.HSVToRGB(Mathf.Lerp(1f / 3f, 0f, i / (float)(Flights.Length - 1)), 0.7f, 0.85f);

    // A URP material of one colour, saved under Assets/Stairs/Materials and reused on the next rebuild.
    static Material Colour(string name, Color c)
    {
        string path = $"Assets/Stairs/Materials/{name}.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            m = new Material(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.defaultMaterial);
            AssetDatabase.CreateAsset(m, path);
        }
        m.color = c; // URP Lit marks _BaseColor as its main colour
        EditorUtility.SetDirty(m);
        return m;
    }

    // One flight starting at z0 from height y0: solid blocks from the ground up, a platform at the top, and a gate around it.
    // nextMat: the next flight's material, for the end of this flight's platform that lies inside the next gate.
    static StairsGate BuildFlight((string name, float rise, float run, int steps) f, float z0, float y0, Color colour, Material nextMat)
    {
        // 1 m of approach at each end, about one walking footfall (0.97 m at 2 m/s): room for the body and feet to get in
        // step with the stairs before the first step, since outside the gate the walk is left to its own controller.
        const float approach = 1f;
        // Gate frame posts are this thick, centred on the gate's ends; colour zones reach their outer faces so the
        // whole frame stands in its flight's colour.
        const float post = 0.06f, zone = approach + post / 2;
        var root = new GameObject(f.name).transform;
        var mat = Colour(f.name, colour);
        for (int i = 0; i < f.steps; i++)
        {
            float top = y0 + (i + 1) * f.rise;
            Block($"{f.name}_Step_{i + 1:00}", new Vector3(0, top / 2, z0 + i * f.run + f.run / 2), new Vector3(Width, top, f.run), root, mat);
        }
        float h = f.steps * f.rise, y1 = y0 + h;
        // The platform is solid pieces, so its sides show which gate (if any) covers each part: this flight's colour
        // for its first `zone`, the next flight's colour for its last `zone`, white in between.
        float p0 = z0 + f.steps * f.run, p1 = p0 + Landing, mid0 = p0 + zone, mid1 = nextMat != null ? p1 - zone : p1;
        Block($"{f.name}_TopLanding_InGate", new Vector3(0, y1 / 2, (p0 + mid0) / 2), new Vector3(Width, y1, zone), root, mat);
        Block($"{f.name}_TopLanding", new Vector3(0, y1 / 2, (mid0 + mid1) / 2), new Vector3(Width, y1, mid1 - mid0), root, NoGate());
        if (nextMat != null)
            Block($"{f.name}_TopLanding_InNextGate", new Vector3(0, y1 / 2, (mid1 + p1) / 2), new Vector3(Width, y1, zone), root, nextMat);
        var gate = new GameObject(f.name + "Gate").AddComponent<StairsGate>();
        gate.transform.SetParent(root);
        gate.transform.position = new Vector3(0, y0 + h / 2, z0 + f.steps * f.run / 2);
        gate.size = new Vector3(Width, h + 1f, f.steps * f.run + 2 * approach);

        // Visible markers where the gate starts and ends: a frame over the walkway, its posts running down to the
        // ground beside the stairs, in the flight's own colour. None of these have colliders, so they change
        // nothing the feet or the gate's measurement can touch. (The platforms above colour the approach floors;
        // only the first flight's approach is on the ground, where a 2 mm overlay paints it.)
        var markMat = mat;
        float zs = z0 - approach, ze = z0 + f.steps * f.run + approach;
        if (y0 == 0f) Marker($"{f.name}Gate_ApproachBottom", new Vector3(0, 0.001f, z0 - zone / 2), new Vector3(Width, 0.002f, zone), gate.transform, mat);
        foreach (var (z, floor, end) in new[] { (zs, y0, "Start"), (ze, y1, "End") })
        {
            var m = new GameObject($"{f.name}Gate_{end}").transform;
            m.SetParent(gate.transform);
            const float tall = 2.2f;
            float side = Width / 2f + post / 2f; // inner face of each post touches the side of the steps
            float top = floor + tall;
            Marker("PostLeft", new Vector3(-side, top / 2, z), new Vector3(post, top, post), m, markMat);
            Marker("PostRight", new Vector3(side, top / 2, z), new Vector3(post, top, post), m, markMat);
            Marker("Bar", new Vector3(0, top, z), new Vector3(2 * side + post, post, post), m, markMat);
        }

        // The markers must sit exactly on the gate box's two ends (to 1 mm), or they would show the wrong place.
        Physics.SyncTransforms();
        float gs = gate.transform.position.z - gate.size.z / 2f, ge = gate.transform.position.z + gate.size.z / 2f;
        if (Mathf.Abs(zs - gs) > 0.001f || Mathf.Abs(ze - ge) > 0.001f)
            throw new System.Exception($"[Stairs] {f.name} gate markers at z {zs:0.000}/{ze:0.000}, but the gate runs {gs:0.000} to {ge:0.000}");
        if (!gate.Contains(new Vector3(0, y0 + 0.01f, zs + 0.001f)) || gate.Contains(new Vector3(0, y0 + 0.01f, zs - 0.001f)) ||
            !gate.Contains(new Vector3(0, y1 + 0.01f, ze - 0.001f)) || gate.Contains(new Vector3(0, y1 + 0.01f, ze + 0.001f)))
            throw new System.Exception($"[Stairs] {f.name} gate does not switch on and off at its markers");
        Debug.Log($"[Stairs] {f.name} gate markers at z {zs:0.000} and {ze:0.000}; the gate switches on and off within 1 mm of each");
        return gate;
    }

    static void Marker(string name, Vector3 pos, Vector3 size, Transform parent, Material mat)
    {
        var go = Block(name, pos, size, parent, mat);
        Object.DestroyImmediate(go.GetComponent<Collider>());
    }

    // "Before" = the stock controller; "after" = with StairsFootIK. Each run climbs every flight and comes back down.
    // StairsRun picks the request up when Play starts.
    [MenuItem("Stairs/Record Before Run")] public static void RecordBefore() => Record("before");
    [MenuItem("Stairs/Record After Run")] public static void RecordAfter() => Record("after");
    // A 0.7 scale character: same proportions, smaller body.
    [MenuItem("Stairs/Record Small Before Run")] public static void RecordSmallBefore() => Record("before", "0.7");
    [MenuItem("Stairs/Record Small After Run")] public static void RecordSmallAfter() => Record("after", "0.7");
    // The same runs with the step planner (DESIGN-step-planner.md) in place of the older foot layers.
    [MenuItem("Stairs/Record Planner Run")] public static void RecordPlanner() => Record("planner");
    [MenuItem("Stairs/Record Small Planner Run")] public static void RecordSmallPlanner() => Record("planner", "0.7");

    // Replays: the inputs of the newest hand-play recording (measurements/play-*.csv), with the stair rules on or off.
    [MenuItem("Stairs/Replay Last Play")] public static void ReplayAfter() => Record("after", "1", LastPlay());
    [MenuItem("Stairs/Replay Last Play Without Stair Rules")] public static void ReplayBefore() => Record("before", "1", LastPlay());

    static string LastPlay()
    {
        var dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "../measurements"));
        var files = System.IO.Directory.Exists(dir) ? System.IO.Directory.GetFiles(dir, "play-*.csv") : new string[0];
        if (files.Length == 0) throw new System.Exception("[Stairs] no hand-play recording yet: press Play, walk, then leave Play mode");
        System.Array.Sort(files);
        return files[^1];
    }

    static void Record(string run, string scale = "1", string replay = null)
    {
        if (EditorApplication.isPlaying) throw new System.Exception("[Stairs] already in Play mode");
        string open = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        if (open != ScenePath && open != DemoPath) throw new System.Exception("[Stairs] open " + ScenePath + " or " + DemoPath + " first");
        SessionState.SetString("Stairs.Run", run + "|" + scale + (replay != null ? "|" + replay : ""));
        EditorApplication.EnterPlaymode();
    }

    [MenuItem("Stairs/Open Side-by-Side Demo")]
    public static void OpenDemo()
    {
        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            EditorSceneManager.OpenScene(DemoPath);
    }

    // Plays the open side-by-side demo with injected W and Tab presses and logs who moved and where the camera is.
    [MenuItem("Stairs/Test Demo Switch")]
    public static void TestDemo()
    {
        if (Object.FindFirstObjectByType<StairsDemoSwitcher>() == null) { Debug.LogWarning("[Stairs] open the side-by-side demo first"); return; }
        SessionState.SetBool("Stairs.DemoTest", true);
        EditorApplication.isPlaying = true;
    }

    [MenuItem("Stairs/Open Test Scene")]
    public static void Open()
    {
        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            EditorSceneManager.OpenScene(ScenePath);
    }

    static GameObject Block(string name, Vector3 pos, Vector3 size, Transform parent, Material mat = null)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent);
        go.transform.position = pos;
        go.transform.localScale = size;
        // Built-in Default-Material draws magenta under URP; use the active pipeline's own default.
        var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        if (rp != null) go.GetComponent<Renderer>().sharedMaterial = mat != null ? mat : rp.defaultMaterial;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI);
        return go;
    }

    // Self-check with the same tool the foot IK will use: a downward raycast.
    // The gate measures the stairs on its own; it must find what the builder made, to within 1 mm.
    static void CheckGate(StairsGate gate, (string name, float rise, float run, int steps) f, float z0)
    {
        gate.Measure();
        Debug.Log($"[Stairs] {f.name} gate measured: {gate.StepCount} steps, rise {gate.Rise * 100:0.00} cm, run {gate.Run * 100:0.00} cm, up {gate.UpDirection}");
        if (gate.StepCount != f.steps || Mathf.Abs(gate.Rise - f.rise) > 0.001f || Mathf.Abs(gate.Run - f.run) > 0.001f || Vector3.Dot(gate.UpDirection, Vector3.forward) < 0.999f)
            throw new System.Exception($"[Stairs] {f.name} gate measurement does not match the stairs that were built");
        // Middle of step 3, found from a point near its front edge.
        if (!gate.StepCentre(new Vector3(0, 0f, z0 + 2 * f.run + 0.01f), out var c, out int n) || n != 2 || Mathf.Abs(c.z - z0 - 2.5f * f.run) > 0.001f)
            throw new System.Exception($"[Stairs] {f.name} gate put the middle of step 3 at z {c.z:0.000} (step {n + 1}), expected {z0 + 2.5f * f.run:0.000}");
        // Top step runs into the landing at the same height: its middle is still half a run past its edge.
        if (!gate.StepCentre(new Vector3(0, 0f, z0 + f.steps * f.run - 0.01f), out c, out n) || n != f.steps - 1 || Mathf.Abs(c.z - z0 - (f.steps - 0.5f) * f.run) > 0.001f)
            throw new System.Exception($"[Stairs] {f.name} gate put the middle of the top step at z {c.z:0.000} (step {n + 1}), expected {z0 + (f.steps - 0.5f) * f.run:0.000}");
        // The ground just before the first step is a cell of its own, one run deep; further back is not.
        if (!gate.StepCentre(new Vector3(0, 0f, z0 - 0.01f), out c, out n) || n != -1 || Mathf.Abs(c.z - z0 + 0.5f * f.run) > 0.001f)
            throw new System.Exception($"[Stairs] {f.name} gate put the ground cell's middle at z {c.z:0.000} (step {n}), expected {z0 - 0.5f * f.run:0.000}");
        if (gate.StepCentre(new Vector3(0, 0f, z0 - f.run - 0.01f), out _, out _))
            throw new System.Exception($"[Stairs] {f.name} gate treated flat ground more than one run before the stairs as a step");
    }

    static void Check((string name, float rise, float run, int steps) f, float z0, float y0)
    {
        Expect($"{f.name} flat before", 0f, z0 - 1f, y0);
        for (int i = 0; i < f.steps; i++)
        {
            Expect($"{f.name} step {i + 1} centre", 0f, z0 + i * f.run + f.run / 2, y0 + (i + 1) * f.rise);
            Expect($"{f.name} step {i + 1} front edge +1mm", 0f, z0 + i * f.run + 0.001f, y0 + (i + 1) * f.rise);
        }
        Expect($"{f.name} top landing", 0f, z0 + f.steps * f.run + 1f, y0 + f.steps * f.rise);
    }

    // Baseline in the prefab's stored (edit-mode) pose; no animation has run yet.
    static void LogBones(Animator anim)
    {
        if (anim == null || !anim.isHuman) throw new System.Exception("[Stairs] character has no humanoid Animator");
        foreach (var bone in new[] { HumanBodyBones.Hips, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes })
        {
            var p = anim.GetBoneTransform(bone).position;
            Debug.Log($"[Stairs] {bone}: x {p.x:0.000} m, y {p.y:0.000} m, z {p.z:0.000} m");
        }
    }

    static void Expect(string label, float x, float z, float y)
    {
        if (!Physics.Raycast(new Vector3(x, 10, z), Vector3.down, out var hit, 20, 1, QueryTriggerInteraction.Ignore))
            throw new System.Exception($"[Stairs] {label}: raycast hit nothing");
        float err = hit.point.y - y;
        Debug.Log($"[Stairs] {label}: z {z:0.000} m, surface {hit.point.y:0.0000} m, expected {y:0.0000} m, error {err * 1000:0.00} mm");
        if (Mathf.Abs(err) > 0.0005f)
            throw new System.Exception($"[Stairs] {label}: surface off by {err * 1000:0.00} mm");
    }
}
