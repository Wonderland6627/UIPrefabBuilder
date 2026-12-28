using System;
using System.IO;
using Indey.UIPrefabBuilder.Core;
using Indey.UIPrefabBuilder.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.UI
{
    // The session owns the timeline and approval state. The document owns the content.
    public sealed class PlanCard
    {
        public string FileName;
        public string SessionStem;
        public string TaskId;
        public string CallId;
        public string Title;
        public string Status;
        public PrefabWorkflowMode Mode;
        public string ApplyTarget;
        public string SelectedHierarchyPath;
        public string AssetScope;

        public const string Draft = "Draft";
        public const string Started = "Build started";
        public const string Completed = "Completed";
        public const string Stopped = "Stopped";
        public const string Failed = "Failed";
        public const string Archived = "Archived";

        [JsonIgnore]
        public string FilePath
        {
            get
            {
                if (string.IsNullOrEmpty(FileName) || FileName != Path.GetFileName(FileName)
                    || !FileName.EndsWith(".plan.md", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid plan file name.");
                var stem = !string.IsNullOrEmpty(SessionStem) ? SessionStem : ConsoleLogger.SessionStem;
                if (string.IsNullOrEmpty(stem))
                    throw new InvalidDataException("Missing session stem for plan file.");
                return Path.Combine(SessionManager.GetSessionPlansDir(stem), FileName);
            }
        }

        private const string Details = "\n\n<details>\n<summary>UI execution details</summary>\n\n```json\n";
        private const string End = "\n```\n\n</details>";
        private static readonly object WriteGate = new object();

        public static PlanCard Create(UIExecutionPlan plan, string taskId, string callId, bool editable)
        {
            var card = new PlanCard
            {
                FileName = SessionManager.MakeStorageName(ExtractTitle(plan.summary), Guid.NewGuid().ToString("N")) + ".plan.md",
                SessionStem = ConsoleLogger.SessionStem,
                TaskId = taskId,
                CallId = callId,
                Status = plan.locked ? Started : editable ? Draft : Archived,
                Mode = PrefabWorkflowContext.Mode,
                ApplyTarget = PrefabWorkflowContext.ApplyTargetPath,
                SelectedHierarchyPath = PrefabWorkflowContext.SelectedHierarchyPath,
                AssetScope = PlanWorkingMemory.TaskAssetScope
            };
            card.Write(plan, create: true);
            return card;
        }

        public UIExecutionPlan Read()
        {
            var text = File.ReadAllText(FilePath).Replace("\r\n", "\n").TrimEnd();
            int split = text.LastIndexOf(Details, StringComparison.Ordinal);
            if (split < 0 || !text.EndsWith(End, StringComparison.Ordinal))
                throw new InvalidDataException("Missing UI execution details in " + FilePath);

            int start = split + Details.Length;
            var data = JObject.Parse(text.Substring(start, text.Length - End.Length - start));
            data["summary"] = text.Substring(0, split);
            return UIExecutionPlan.FromToken(data);
        }

        public UIExecutionPlan SaveDraft(UIExecutionPlan edited, string originalJson)
        {
            lock (WriteGate)
            {
                var current = ReadDraft();
                if (edited.locked || current.ToJson() != originalJson)
                    throw new InvalidOperationException("Plan changed on disk. Reopen it before editing.");
                var error = edited.Validate();
                if (error != null) throw new InvalidDataException(error);
                Write(edited);
                return Read();
            }
        }

        // Commit the lock before dispatch. Even a session saved before a crash cannot replay it.
        public UIExecutionPlan StartBuild()
        {
            lock (WriteGate)
            {
                var plan = ReadDraft();
                var error = plan.Validate();
                if (error != null) throw new InvalidDataException(error);
                plan.PrepareForBuild(path => UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Sprite>(path) != null);
                plan.locked = true;
                Write(plan);
                Status = Started;
                return plan;
            }
        }

        private UIExecutionPlan ReadDraft()
        {
            if (Status != Draft) throw new InvalidOperationException("Plan is read-only.");
            var plan = Read();
            if (!plan.locked) return plan;
            Status = Started;
            throw new InvalidOperationException("Build already started.");
        }

        private void Write(UIExecutionPlan plan, bool create = false)
        {
            var data = JObject.FromObject(plan);
            data.Remove("summary");
            var body = (plan.summary ?? "").Trim();
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, body + Details + data.ToString(Formatting.Indented) + End + "\n");
                if (create) File.Move(temp, path);
                else File.Replace(temp, path, null);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }

            Title = ExtractTitle(body);
        }

        private static string ExtractTitle(string body)
        {
            var firstLine = (body ?? "").Trim().Split('\n')[0].Trim('#', ' ', '*', '\r');
            if (firstLine.Length == 0) return "UI Plan";
            return firstLine.Length > 96 ? firstLine.Substring(0, 96) + "…" : firstLine;
        }
    }
}
