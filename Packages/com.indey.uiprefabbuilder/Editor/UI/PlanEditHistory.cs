using System.Collections.Generic;
using System.Linq;
using Indey.UIPrefabBuilder.Core;

namespace Indey.UIPrefabBuilder.UI
{
    // Window-local: reviewing a plan must never undo a scene edit or a Build.
    internal sealed class PlanEditHistory
    {
        private const int MaxSteps = 64;
        private readonly List<Snapshot> _states = new List<Snapshot>();
        private int _index;
        private string _group;

        private readonly struct Snapshot
        {
            public readonly string Json;
            public readonly int[] Hidden;

            public Snapshot(string json, int[] hidden)
            {
                Json = json;
                Hidden = hidden;
            }

            public bool Matches(Snapshot other) => Json == other.Json && Hidden.SequenceEqual(other.Hidden);
        }

        public bool CanUndo => _index > 0;
        public bool CanRedo => _index + 1 < _states.Count;
        public string CurrentJson => _states[_index].Json;

        public void Reset(UIExecutionPlan plan, HashSet<PlanHierarchyNode> hidden)
        {
            _states.Clear();
            _states.Add(Capture(plan, hidden));
            _index = 0;
            EndGroup();
        }

        public void EndGroup() => _group = null;

        public void MarkSaved(string savedJson)
        {
            // The Markdown writer normalizes whitespace. Redo should reach the
            // exact saved state, without turning Save into another undo step.
            _states[_index] = new Snapshot(savedJson, _states[_index].Hidden);
            EndGroup();
        }

        public void Record(UIExecutionPlan plan, HashSet<PlanHierarchyNode> hidden, string group)
        {
            var next = Capture(plan, hidden);
            if (next.Matches(_states[_index])) return;
            if (CanRedo) _states.RemoveRange(_index + 1, _states.Count - _index - 1);
            if (group != null && group == _group && CanUndo)
            {
                // A cancelled picker or drag can return to its starting value.
                if (next.Matches(_states[_index - 1]))
                {
                    _states.RemoveAt(_index--);
                    EndGroup();
                    return;
                }
                _states[_index] = next;
                return;
            }

            _group = group;
            _states.Add(next);
            if (_states.Count > MaxSteps + 1) _states.RemoveAt(0);
            else _index++;
        }

        public bool Move(bool redo, bool editable, ref UIExecutionPlan plan, HashSet<PlanHierarchyNode> hidden)
        {
            if (redo ? !CanRedo : !CanUndo) return false;
            int target = _index + (redo ? 1 : -1);
            var state = _states[target];
            if (state.Json != CurrentJson)
            {
                if (!editable || plan.locked) return false;
                var restored = UIExecutionPlan.FromJson(state.Json);
                if (restored == null || restored.locked) return false;
                plan = restored;
            }

            hidden.Clear();
            foreach (var i in state.Hidden) hidden.Add(plan.hierarchyNodes[i]);
            _index = target;
            EndGroup();
            return true;
        }

        private Snapshot Capture(UIExecutionPlan plan, HashSet<PlanHierarchyNode> hidden)
        {
            var json = plan.ToJson();
            // Visibility-only changes share the same serialized plan. Indices
            // survive renames and deserialization, unlike object references.
            if (_states.Count > 0 && json == CurrentJson) json = CurrentJson;
            var indices = new List<int>(hidden.Count);
            for (int i = 0; i < plan.hierarchyNodes.Count; i++)
                if (hidden.Contains(plan.hierarchyNodes[i])) indices.Add(i);
            return new Snapshot(json, indices.ToArray());
        }
    }
}
