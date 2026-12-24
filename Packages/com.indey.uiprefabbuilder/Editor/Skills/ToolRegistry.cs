using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Core;
using Indey.UIPrefabBuilder.Logging;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.Skills
{
    public class ToolRegistry
    {
        private readonly ToolExecutor _executor = new ToolExecutor();
        private JArray _cachedDefinitions;
        private HashSet<string> _toolNames;

        public JArray Definitions
        {
            get
            {
                if (_cachedDefinitions == null) Rebuild();
                return _cachedDefinitions;
            }
        }

        public void BeginTask()
        {
            _executor.BeginTask();
        }

        public void Rebuild()
        {
            _cachedDefinitions = ToolDefinitions.BuildAll();
            _toolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tool in _cachedDefinitions)
            {
                var name = tool["function"]?["name"]?.ToString();
                if (!string.IsNullOrEmpty(name))
                    _toolNames.Add(name);
            }
            ConsoleLogger.LogVolatile($"[ToolRegistry] Registered {_toolNames.Count} tools.");
        }

        public JArray DefinitionsFor(PrefabWorkflowMode mode)
        {
            return DefinitionsFor(mode, AgentPhase.Idle);
        }

        public JArray DefinitionsFor(PrefabWorkflowMode mode, AgentPhase phase)
        {
            return DefinitionsFor(mode, phase, null);
        }

        public JArray DefinitionsFor(PrefabWorkflowMode mode, AgentPhase phase, HashSet<string> restrictTo)
        {
            var filtered = new JArray();
            foreach (var tool in Definitions)
            {
                var name = tool["function"]?["name"]?.ToString();
                if (mode != PrefabWorkflowMode.Modify
                    && string.Equals(name, "apply_prefab", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (mode != PrefabWorkflowMode.New
                    && string.Equals(name, "request_prefab_edit", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (phase != AgentPhase.Idle && !AgentPhaseTools.IsAllowed(phase, name))
                    continue;
                if (restrictTo != null && (string.IsNullOrEmpty(name) || !restrictTo.Contains(name)))
                    continue;
                filtered.Add(tool.DeepClone());
            }
            return filtered;
        }

        public bool HasTool(string name)
        {
            if (_toolNames == null) Rebuild();
            return _toolNames.Contains(name);
        }

        public string Execute(string toolName, string argumentsJson)
        {
            return _executor.Execute(toolName, argumentsJson);
        }

        public IReadOnlyCollection<string> ToolNames
        {
            get
            {
                if (_toolNames == null) Rebuild();
                return _toolNames;
            }
        }

    }
}
