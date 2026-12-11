using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

// Request-file bridge: Claude drops a .req file into <project>/ClaudeTasks/ holding one line,
// either "refresh" or a menu path under "Stairs/". The open editor runs it and writes a
// .done file with the same name containing "ok" or "error: ...".
[InitializeOnLoad]
static class ClaudeTaskBridge
{
    static readonly string Dir = Path.GetFullPath(Path.Combine(Application.dataPath, "../ClaudeTasks"));
    static double next;

    static ClaudeTaskBridge()
    {
        Directory.CreateDirectory(Dir);
        EditorApplication.update += Poll;
    }

    static void Poll()
    {
        if (EditorApplication.timeSinceStartup < next || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        next = EditorApplication.timeSinceStartup + 0.5;

        var req = Directory.GetFiles(Dir, "*.req").OrderBy(File.GetCreationTimeUtc).FirstOrDefault();
        if (req == null) return;
        string cmd = File.ReadAllText(req).Trim();
        File.Delete(req); // delete first so a task never runs twice, even if it triggers a script reload

        string error = null;
        // Menu commands log their exceptions instead of throwing, so catch them from the log.
        Application.LogCallback onLog = (msg, _, type) => { if (type is LogType.Error or LogType.Exception) error ??= msg; };
        Application.logMessageReceived += onLog;
        try
        {
            if (cmd == "refresh") AssetDatabase.Refresh();
            else if (!cmd.StartsWith("Stairs/")) error = "only \"refresh\" or menu items under Stairs/ are allowed";
            else if (!EditorApplication.ExecuteMenuItem(cmd)) error = "no such menu item";
        }
        catch (Exception e) { error = e.Message; }
        finally { Application.logMessageReceived -= onLog; }

        string result = error == null ? "ok" : "error: " + error;
        File.WriteAllText(Path.ChangeExtension(req, ".done"), result + "\n");
        Debug.Log($"[ClaudeTasks] {Path.GetFileName(req)}: {cmd} -> {result}");
    }
}
