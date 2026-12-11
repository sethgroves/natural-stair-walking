using StarterAssets;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Side-by-side demo (Stairs/Build Side-by-Side Demo): two identical characters, one with the stair rules (StairsFootIK,
// the current layers) and one stock. Tab switches which one you control; the camera follows it. The other one stands still.
public class StairsDemoSwitcher : MonoBehaviour
{
    public GameObject withRules, stock;
    StairsFollowCamera cam;
    GameObject active;

    // Called by StairsRun.Begin when Play is pressed in a scene that has this component.
    public void Begin()
    {
        withRules.AddComponent<StairsFootIK>(); // stepPlanner off: the current script
        cam = Camera.main.gameObject.AddComponent<StairsFollowCamera>();
        Select(withRules);
    }

    void Update()
    {
        if (cam != null && Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame) Select(active == withRules ? stock : withRules);
    }

    void Select(GameObject next)
    {
        active = next;
        // Off first, then on: a PlayerInput only gets the keyboard if no other enabled one holds it (switching back,
        // or at start depending on load order, the selected character got no keyboard and wouldn't move).
        foreach (var c in new[] { withRules, stock })
        {
            var input = c.GetComponent<StarterAssetsInputs>();
            input.move = input.look = Vector2.zero; input.sprint = input.jump = false; // don't keep walking on a key held at the switch
            c.GetComponent<PlayerInput>().enabled = false;
        }
        next.GetComponent<PlayerInput>().enabled = true;
        cam.target = next.GetComponent<ThirdPersonController>().CinemachineCameraTarget.transform;
    }

#if UNITY_EDITOR
    // Stairs/Test Demo Switch: walks each character with injected W and Tab key presses and logs who moved and where
    // the camera sits, then leaves Play.
    public System.Collections.IEnumerator SelfTest()
    {
        var settings = InputSystem.settings; var was = settings.editorInputBehaviorInPlayMode;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        var kb = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
        System.Collections.IEnumerator Press(Key k, float seconds)
        {
            for (float t = 0f; t < seconds; t += Time.deltaTime) { InputSystem.QueueStateEvent(kb, new KeyboardState(k)); yield return null; }
            InputSystem.QueueStateEvent(kb, new KeyboardState()); yield return null; yield return null;
        }
        string Report(string label)
        {
            var body = active.transform; Vector3 c = Camera.main.transform.position - body.position;
            float pitch = Camera.main.transform.eulerAngles.x; if (pitch > 180f) pitch -= 360f;
            return $"{label}: active {active.name}, camera {c.y:F2} m above the feet and {new Vector2(c.x, c.z).magnitude:F2} m away, pitch {pitch:F0} deg";
        }
        yield return new WaitForSeconds(0.5f);
        var start = new[] { withRules.transform.position, stock.transform.position };
        string Moved() => $"moved: with rules {(withRules.transform.position - start[0]).magnitude:F2} m, stock {(stock.transform.position - start[1]).magnitude:F2} m";
        var log = new System.Text.StringBuilder();
        yield return Press(Key.W, 1f); log.AppendLine(Report("start") + ", " + Moved());
        start = new[] { withRules.transform.position, stock.transform.position };
        yield return Press(Key.Tab, 0.02f); yield return Press(Key.W, 1f); log.AppendLine(Report("after Tab") + ", " + Moved());
        start = new[] { withRules.transform.position, stock.transform.position };
        yield return Press(Key.Tab, 0.02f); yield return Press(Key.W, 1f); log.AppendLine(Report("after Tab again") + ", " + Moved());
        settings.editorInputBehaviorInPlayMode = was;
        Debug.Log("[Stairs] demo test\n" + log);
        UnityEditor.EditorApplication.isPlaying = false;
    }
#endif

    void OnGUI()
    {
        if (cam == null) return;
        string who = active == withRules ? "WITH stair rules (left stairs have the gate)" : "STOCK character, no rules";
        GUI.Label(new Rect(12, 10, 700, 24), $"Controlling: {who}    [Tab] switch character");
    }
}
