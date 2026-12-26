using System;
using System.Collections.Generic;
using HB.UIResolution.Flow;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace HB.UIResolution.Editor.Flow
{
    /// <summary>플로우의 할 일을 차례대로 늘어놓는 판. 자리는 늘 자동이고, 노드를 끌어 놓은 자리는 차례를 바꾸는 데만 쓴다.</summary>
    internal sealed class FlowGraphView : GraphView
    {
        private const float k_Margin = 20f;
        private const float k_GapX = 34f;
        private const float k_GapY = 28f;
        private const float k_UnknownHeight = 100f;
        private const long k_LayoutDelayMs = 50;

        private readonly List<FlowNode> m_Steps = new List<FlowNode>();
        /// <summary>i번째가 i번째 노드와 다음 노드를 잇는다.</summary>
        private readonly List<Edge> m_Edges = new List<Edge>();
        /// <summary>노드가 있어야 할 자리. 높이는 그 줄에서 가장 큰 노드에 맞춘다.</summary>
        private readonly List<Rect> m_Slots = new List<Rect>();
        private readonly VisualElement m_DropMarker = new VisualElement { name = "drop-marker", pickingMode = PickingMode.Ignore };
        private Vector2 m_Mouse;
        private bool m_RelayoutQueued;

        internal IReadOnlyList<FlowNode> Steps => m_Steps;
        /// <summary>치는 중이라 아직 글에 넣지 않은 칸이 있는가.</summary>
        internal bool IsTyping => m_Steps.Exists(n => n.IsTyping);

        /// <summary>몇 번째 노드의 줄을 이 글로 고친다.</summary>
        internal event Action<int, string> Edited;
        /// <summary>노드들을 몇 번째 노드 앞으로 옮긴다 (옮기기 전 차례로 센다).</summary>
        internal event Action<List<int>, int> Moved;
        internal event Action<List<int>> Deleted;

        internal FlowGraphView()
        {
            SetupZoom(ContentZoomer.DefaultMinScale, 1f);
            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());
            var grid = new GridBackground();
            Insert(0, grid);
            grid.StretchToParentSize();

            m_DropMarker.style.position = Position.Absolute;
            m_DropMarker.style.width = 4f;
            m_DropMarker.style.backgroundColor = new Color(0.3f, 0.6f, 1f);
            m_DropMarker.style.display = DisplayStyle.None;
            contentViewContainer.Add(m_DropMarker);

            graphViewChanged = OnGraphChanged;
            deleteSelection = (operation, askUser) =>
            {
                // 입력칸에서 글자를 지우려던 것이면 노드를 지우지 않는다.
                if (!(focusController.focusedElement is VisualElement focused) || focused.GetFirstOfType<TextField>() == null)
                    DeleteSelected();
            };
            RegisterCallback<MouseUpEvent>(e => m_Mouse = e.mousePosition, TrickleDown.TrickleDown);
            RegisterCallback<MouseMoveEvent>(e =>
            {
                m_Mouse = e.mousePosition;
                UpdateDropMarker();
            }, TrickleDown.TrickleDown);
            RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (e.oldRect.width != e.newRect.width)
                    Relayout();
            });
        }

        protected override bool canCopySelection => false;
        protected override bool canCutSelection => false;

        public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
        {
            if (SelectedIndexes().Count > 0)
                evt.menu.AppendAction("지우기", _ => DeleteSelected());
        }

        private void DeleteSelected()
        {
            List<int> selected = SelectedIndexes();
            if (selected.Count > 0)
                Deleted?.Invoke(selected);
        }

        internal void Show(IReadOnlyList<FlowItem> items)
        {
            while (m_Steps.Count > items.Count)
                RemoveLast();
            while (m_Steps.Count < items.Count)
                AddLast();
            for (int i = 0; i < items.Count; i++)
                m_Steps[i].Bind(items[i], i);
            Relayout();
        }

        private void AddLast()
        {
            var node = new FlowNode();
            node.Edited += (n, line) => Edited?.Invoke(m_Steps.IndexOf(n), line);
            node.FieldFocused += n =>
            {
                if (!n.selected)
                    Select(m_Steps.IndexOf(n), 1);
            };
            node.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (e.oldRect.height != e.newRect.height)
                    QueueRelayout();
            });
            AddElement(node);
            if (m_Steps.Count > 0)
            {
                Edge edge = m_Steps[m_Steps.Count - 1].Out.ConnectTo(node.In);
                edge.capabilities = 0;
                edge.pickingMode = PickingMode.Ignore;
                edge.edgeControl.pickingMode = PickingMode.Ignore;
                m_Edges.Add(edge);
                AddElement(edge);
            }
            m_Steps.Add(node);
        }

        private void RemoveLast()
        {
            FlowNode node = m_Steps[m_Steps.Count - 1];
            m_Steps.RemoveAt(m_Steps.Count - 1);
            if (m_Edges.Count > 0)
            {
                Edge edge = m_Edges[m_Edges.Count - 1];
                m_Edges.RemoveAt(m_Edges.Count - 1);
                edge.output.Disconnect(edge);
                RemoveElement(edge);
            }
            RemoveFromSelection(node);
            RemoveElement(node);
        }

        /// <summary>노드마다 높이가 정해질 때 부르므로 모아서 한 번만 한다.</summary>
        private void QueueRelayout()
        {
            if (m_RelayoutQueued)
                return;
            m_RelayoutQueued = true;
            schedule.Execute(Relayout);
        }

        private void Relayout()
        {
            m_RelayoutQueued = false;
            m_Slots.Clear();
            int columns = Mathf.Max(1, Mathf.FloorToInt((layout.width - k_Margin) / (FlowNode.Width + k_GapX)));
            float y = k_Margin;
            for (int first = 0; first < m_Steps.Count; first += columns)
            {
                int end = Mathf.Min(first + columns, m_Steps.Count);
                float height = 0f;
                for (int i = first; i < end; i++)
                {
                    float own = m_Steps[i].layout.height;
                    height = Mathf.Max(height, float.IsNaN(own) || own <= 0f ? k_UnknownHeight : own);
                }
                for (int i = first; i < end; i++)
                {
                    var slot = new Rect(k_Margin + (i - first) * (FlowNode.Width + k_GapX), y, FlowNode.Width, height);
                    m_Slots.Add(slot);
                    m_Steps[i].SetPosition(slot);
                }
                y += height + k_GapY;
            }
            // 다음 줄로 넘어가는 선은 노드를 가로지르므로 숨긴다. 차례는 번호로 보인다.
            for (int i = 0; i < m_Edges.Count; i++)
                m_Edges[i].visible = m_Slots[i].y == m_Slots[i + 1].y;
        }

        internal List<int> SelectedIndexes()
        {
            var indexes = new List<int>();
            for (int i = 0; i < m_Steps.Count; i++)
            {
                if (m_Steps[i].selected)
                    indexes.Add(i);
            }
            return indexes;
        }

        /// <summary>글을 고치면 노드 수가 줄기도 하므로(맨 위로 온 timeout 줄은 노드가 아니다) 있는 데까지만 고른다.</summary>
        internal void Select(int first, int count)
        {
            ClearSelection();
            for (int i = first; i < Mathf.Min(first + count, m_Steps.Count); i++)
                AddToSelection(m_Steps[i]);
        }

        // 막 넣은 노드는 자리와 크기가 한 번 그려진 뒤에 정해진다.
        internal void FocusSecondField(int index) => schedule.Execute(m_Steps[index].FocusSecondField).StartingIn(k_LayoutDelayMs);

        /// <summary>노드가 창 밖에 있으면 보이는 데까지만 판을 민다.</summary>
        internal void Reveal(int index) => schedule.Execute(() => RevealNow(index)).StartingIn(k_LayoutDelayMs);

        private void RevealNow(int index)
        {
            if (index >= m_Slots.Count)
                return;
            float scale = viewTransform.scale.x;
            Vector2 origin = viewTransform.position;
            Rect slot = m_Slots[index];
            Vector2 min = origin + slot.min * scale, max = origin + slot.max * scale;
            var move = new Vector2(ShiftInto(min.x, max.x, layout.width), ShiftInto(min.y, max.y, layout.height));
            if (move != Vector2.zero)
                UpdateViewTransform(origin + move, viewTransform.scale);
        }

        private static float ShiftInto(float min, float max, float size)
        {
            if (min < 0f || max - min > size)
                return k_Margin - min;
            return max > size ? Mathf.Max(size - max - k_Margin, k_Margin - min) : 0f;
        }

        // ───────────── 끌어서 차례 바꾸기 ─────────────

        private bool IsDraggingSteps()
        {
            for (int i = 0; i < m_Steps.Count; i++)
            {
                if (m_Steps[i].selected && (m_Steps[i].GetPosition().position - m_Slots[i].position).sqrMagnitude > 1f)
                    return true;
            }
            return false;
        }

        private void UpdateDropMarker()
        {
            bool dragging = IsDraggingSteps();
            m_DropMarker.style.display = dragging ? DisplayStyle.Flex : DisplayStyle.None;
            if (!dragging)
                return;
            DropIndex(out Rect beside, out bool after);
            m_DropMarker.style.left = (after ? beside.xMax + k_GapX * 0.5f : beside.xMin - k_GapX * 0.5f) - 2f;
            m_DropMarker.style.top = beside.yMin;
            m_DropMarker.style.height = beside.height;
            m_DropMarker.BringToFront();
        }

        /// <summary>마우스 자리에 놓으면 몇 번째 노드 앞인가. 같은 줄에서 가운데를 넘지 않은 첫 노드의 앞이고, 없으면 그 줄의 끝이다.</summary>
        private int DropIndex(out Rect beside, out bool after)
        {
            Vector2 point = contentViewContainer.WorldToLocal(m_Mouse);
            int last = m_Slots.Count - 1;
            for (int i = 0; ; i++)
            {
                beside = m_Slots[i];
                after = false;
                bool isLastRow = beside.y == m_Slots[last].y;
                if (!isLastRow && point.y > beside.yMax + k_GapY * 0.5f)
                    continue;
                if (point.x < beside.center.x)
                    return i;
                after = true;
                if (i == last || m_Slots[i + 1].y != beside.y)
                    return i + 1;
            }
        }

        private GraphViewChange OnGraphChanged(GraphViewChange change)
        {
            if (change.movedElements == null)
                return change;
            List<int> moved = SelectedIndexes();
            int to = DropIndex(out _, out _);
            // 끌기 처리가 끝난 뒤에 노드를 제자리로 돌린다.
            schedule.Execute(() =>
            {
                m_DropMarker.style.display = DisplayStyle.None;
                Moved?.Invoke(moved, to);
                Relayout();
            });
            return change;
        }
    }
}
