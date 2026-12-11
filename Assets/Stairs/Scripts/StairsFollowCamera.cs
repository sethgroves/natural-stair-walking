using StarterAssets;
using UnityEngine;

// Camera for walking the stairs by hand, framed on the legs and lower body. The mouse turns it (ThirdPersonController
// turns its camera target); it orbits a point at pivotHeight above the character's feet instead of the head, close in.
// The pivot's height is eased, so the controller stepping the body up a whole step doesn't jolt the picture.
// Added only when Play is pressed by hand, so recorded runs keep the fixed side view.
public class StairsFollowCamera : MonoBehaviour
{
    public Transform target;              // the controller's camera target (gives the mouse look)
    public float distance = 2.6f;         // m from the pivot
    public float pivotHeight = 0.55f;     // m above the feet: knees to hips
    public float heightSmoothTime = 0.15f;

    Transform body; float pivotY, pivotVel;

    void LateUpdate()
    {
        if (target == null) return;
        var c = target.GetComponentInParent<ThirdPersonController>();
        if (c == null) return;
        if (c.transform != body) { body = c.transform; pivotY = body.position.y + pivotHeight; pivotVel = 0f; }
        pivotY = Mathf.SmoothDamp(pivotY, body.position.y + pivotHeight, ref pivotVel, heightSmoothTime);
        Vector3 pivot = new(body.position.x, pivotY, body.position.z);
        transform.SetPositionAndRotation(pivot - target.forward * distance, target.rotation);
    }
}
