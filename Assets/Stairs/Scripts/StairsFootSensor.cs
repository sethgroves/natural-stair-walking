using System.Collections.Generic;
using UnityEngine;

// Whole-foot clipping sensor. Each foot is two boxes fitted to the character's own foot mesh: one around the part
// skinned to the foot bone (heel to ball), one around the part skinned to the toe bone. Every frame, after the stair
// rules have posed the legs, each box is checked against the level's colliders; a box more than Tolerance inside
// one is a clip. Each clip is logged once when it ends: which foot and part, how deep, which object, where, when.
// StairsFootIK uses the same boxes to keep the whole foot above the steps (ClearHeight).
[DefaultExecutionOrder(90)] // after StairsFootIK (50) poses the legs, before StairsRun (100) records the frame
public class StairsFootSensor : MonoBehaviour
{
    public const float Tolerance = 0.002f; // deeper than this counts as a clip (2 mm)

    public class Part { public string name; public Transform bone; public Vector3 centre, half; } // box in bone space
    public class Foot
    {
        public string name; public Part[] parts;
        public float depth;                     // deepest this frame (m), 0 if clear
        public bool clipping; public int startFrame; public float startTime;
        public float worst; public string worstPart, worstHit; public Vector3 worstPoint; public bool worstPlanted;
    }

    public Foot[] feet;
    public readonly List<string> clips = new();   // one line per clip, for the run summary
    StairsFootIK ik;
    BoxCollider probe;
    int frame;

    void Awake()
    {
        var a = GetComponent<Animator>();
        ik = GetComponent<StairsFootIK>();
        feet = new[] { new Foot { name = "left", parts = BuildParts(transform, a, true) },
                       new Foot { name = "right", parts = BuildParts(transform, a, false) } };
        probe = MakeProbe("FootSensorProbe");
        foreach (var f in feet) foreach (var p in f.parts)
            Debug.Log(FormattableString($"[Stairs] foot sensor: {f.name} {p.name} box {Vector3.Scale(p.half * 2f, p.bone.lossyScale) * 100f} cm"));
    }

    static string FormattableString(System.FormattableString s) => System.FormattableString.Invariant(s);

    // Boxes around the mesh vertices skinned mostly to the foot bone and to the toe bone, in each bone's own space.
    public static Part[] BuildParts(Transform root, Animator a, bool left)
    {
        var bones = new[] { a.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot),
                            a.GetBoneTransform(left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes) };
        var bounds = new Bounds?[2];
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            var mesh = smr.sharedMesh; if (mesh == null) continue;
            var verts = mesh.vertices; var weights = mesh.boneWeights; var bind = mesh.bindposes; var smrBones = smr.bones;
            if (verts.Length == 0 || weights.Length != verts.Length) continue;
            for (int v = 0; v < verts.Length; v++)
            {
                int bi = weights[v].boneIndex0; // the bone with the largest weight
                for (int k = 0; k < 2; k++)
                {
                    if (smrBones[bi] != bones[k]) continue;
                    Vector3 local = bind[bi].MultiplyPoint3x4(verts[v]);
                    if (bounds[k] is Bounds b) { b.Encapsulate(local); bounds[k] = b; } else bounds[k] = new Bounds(local, Vector3.zero);
                }
            }
        }
        var parts = new List<Part>();
        string[] names = { "heel to ball", "toes" };
        for (int k = 0; k < 2; k++)
            if (bounds[k] is Bounds b) parts.Add(new Part { name = names[k], bone = bones[k], centre = b.center, half = b.extents });
            else Debug.LogError($"[Stairs] foot sensor: no mesh skinned to {bones[k].name}; that part of the foot is not sensed");
        return parts.ToArray();
    }

    public static void Pose(Part p, Vector3 offset, out Vector3 centre, out Vector3 half, out Quaternion rot)
    {
        centre = p.bone.TransformPoint(p.centre) + offset;
        half = Vector3.Scale(p.half, p.bone.lossyScale);
        rot = p.bone.rotation;
    }

    // How far the whole foot (all its parts, moved by offset) reaches along dir: rear-most and front-most points.
    public static void Extent(Part[] parts, Vector3 offset, Vector3 dir, out float min, out float max)
    {
        min = float.MaxValue; max = float.MinValue;
        foreach (var p in parts)
        {
            Pose(p, offset, out var c, out var half, out var rot);
            for (int k = 0; k < 8; k++)
            {
                float d = Vector3.Dot(c + rot * Vector3.Scale(half, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1)), dir);
                min = Mathf.Min(min, d); max = Mathf.Max(max, d);
            }
        }
    }

    // The shortest move that takes every part of the foot (moved by offset) out of whatever it is inside:
    // backwards off a riser, up out of a tread. A few rounds, deepest overlap first.
    public static Vector3 PushOut(Part[] parts, Vector3 offset, Transform self, BoxCollider probe)
    {
        Vector3 push = Vector3.zero;
        for (int round = 0; round < 4; round++)
        {
            Vector3 move = Vector3.zero; float deepest = 0f;
            foreach (var p in parts)
            {
                Pose(p, offset + push, out var c, out var half, out var rot);
                foreach (var col in Physics.OverlapBox(c, half, rot, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (Ours(col, self)) continue;
                    probe.size = half * 2f;
                    if (Physics.ComputePenetration(probe, c, rot, col, col.transform.position, col.transform.rotation, out var dir, out float dist) && dist > deepest)
                    { deepest = dist; move = dir * dist; }
                }
            }
            if (deepest <= 0f) break;
            push += move;
        }
        return push;
    }

    // A trigger box for ComputePenetration, on Ignore Raycast so no other query sees it.
    public static BoxCollider MakeProbe(string name)
    {
        var b = new GameObject(name) { layer = 2 }.AddComponent<BoxCollider>();
        b.isTrigger = true;
        return b;
    }

    static bool Ours(Collider c, Transform self) => c.isTrigger || c.transform.IsChildOf(self) || c.gameObject.layer == 2;

    // Where a part would be if the foot bone were at ankle with rotation footRot (the toes keep their current bend
    // relative to the foot). For checking a pose the foot will have later in a swing, not the one it has now.
    public static void PoseAs(Part p, Transform foot, Vector3 ankle, Quaternion footRot, out Vector3 centre, out Vector3 half, out Quaternion rot)
    {
        Quaternion inv = Quaternion.Inverse(foot.rotation);
        Vector3 bonePos = ankle + footRot * (inv * (p.bone.position - foot.position));
        rot = footRot * (inv * p.bone.rotation);
        centre = bonePos + rot * Vector3.Scale(p.centre, p.bone.lossyScale);
        half = Vector3.Scale(p.half, p.bone.lossyScale);
    }

    // ClearHeight for the pose PoseAs describes.
    public static float ClearHeightAs(Part p, Transform foot, Vector3 ankle, Quaternion footRot, Transform self, float above)
    {
        PoseAs(p, foot, ankle, footRot, out var c, out var half, out var rot);
        return Cast(c, half, rot, self, above);
    }

    // How far a foot part, moved by offset, must rise to be clear of everything under it (0 if already clear).
    // Casts the box straight down from `above` metres higher and sees where it first touches.
    public static float ClearHeight(Part p, Vector3 offset, Transform self, float above)
    {
        Pose(p, offset, out var c, out var half, out var rot);
        return Cast(c, half, rot, self, above);
    }

    static float Cast(Vector3 c, Vector3 half, Quaternion rot, Transform self, float above)
    {
        float lift = 0f;
        foreach (var hit in Physics.BoxCastAll(c + Vector3.up * above, half, Vector3.down, rot, above, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (!Ours(hit.collider, self)) lift = Mathf.Max(lift, hit.distance <= 0f ? above : above - hit.distance);
        return lift;
    }

    void LateUpdate()
    {
        for (int i = 0; i < 2; i++)
        {
            var f = feet[i];
            f.depth = 0f; string part = null, hitName = null; Vector3 point = default;
            foreach (var p in f.parts)
            {
                Pose(p, Vector3.zero, out var c, out var half, out var rot);
                foreach (var col in Physics.OverlapBox(c, half, rot, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (Ours(col, transform)) continue;
                    probe.size = half * 2f;
                    if (Physics.ComputePenetration(probe, c, rot, col, col.transform.position, col.transform.rotation, out var dir, out float dist) && dist > f.depth)
                    { f.depth = dist; part = p.name; hitName = col.name; point = c - dir * dist; }
                }
            }
            bool clip = f.depth > Tolerance;
            bool planted = ik != null && ik.planted[i];
            if (clip && !f.clipping) { f.clipping = true; f.startFrame = frame; f.startTime = Time.time; f.worst = 0f; }
            if (clip && f.depth > f.worst) { f.worst = f.depth; f.worstPart = part; f.worstHit = hitName; f.worstPoint = point; f.worstPlanted = planted; }
            if (!clip && f.clipping) End(f);
        }
        frame++;
    }

    void End(Foot f)
    {
        f.clipping = false;
        string gate = "outside every gate";
        foreach (var g in FindObjectsByType<StairsGate>(FindObjectsInactive.Exclude)) if (g.Contains(f.worstPoint)) { gate = "in " + g.name; break; }
        string line = FormattableString($"clip: {f.name} foot {f.worstPart} up to {f.worst * 100f:0.0} cm into {f.worstHit} at ({f.worstPoint.x:0.00}, {f.worstPoint.y:0.00}, {f.worstPoint.z:0.00}), frames {f.startFrame}-{frame - 1} (t {f.startTime:0.00} s), foot {(f.worstPlanted ? "planted" : "swinging")}, {gate}");
        clips.Add(line);
        Debug.Log("[Stairs] " + line);
    }

    // Close any clip still open (end of a run) so it is reported.
    public void Flush() { foreach (var f in feet) if (f.clipping) End(f); }

    void OnDestroy() { if (probe != null) Destroy(probe.gameObject); }
}
