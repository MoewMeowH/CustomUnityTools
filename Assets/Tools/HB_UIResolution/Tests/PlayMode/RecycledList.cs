using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace HB.UIResolution.Tests
{
    /// <summary>칸을 보이는 만큼만 만들어 돌려쓰는 세로 목록. 게임이 직접 만든 것처럼 ScrollRect 없이 끌기를 받고, 떼면 굴러간다.</summary>
    internal sealed class RecycledList : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public Action<Transform, int> Bind;
        public int Count;
        public bool HasInertia = true;
        /// <summary>1초 뒤에 남는 속도의 비율.</summary>
        public float Remaining = 0.01f;
        /// <summary>쪽 길이. 0이 아니면 놓은 데서 가까운 쪽으로 붙는다 (절반을 넘겨야 넘어간다).</summary>
        public float Page;
        /// <summary>첫 칸이 맨 아래에 있고 위로 쌓인다.</summary>
        public bool IsFromBottom;
        /// <summary>칸은 제자리에 두고 내용만 바꾼다.</summary>
        public bool IsInPlace;

        private RectTransform[] m_Cells;
        private int[] m_Shown;
        private float m_CellHeight;
        private float m_ViewHeight;
        private float m_Velocity;
        private float m_SnapTo;
        private bool m_IsDragging;
        private float m_DragStart;
        private float m_OffsetAtDragStart;
        private float m_LastOffset;

        /// <summary>첫 칸에서 멀어진 거리.</summary>
        public float Offset { get; private set; }

        public void Fill(RectTransform[] cells, float cellHeight, float viewHeight)
        {
            m_Cells = cells;
            m_Shown = new int[cells.Length];
            m_CellHeight = cellHeight;
            m_ViewHeight = viewHeight;
            Refresh();
        }

        /// <summary>보이는 칸의 내용을 다시 채운다.</summary>
        public void Refresh()
        {
            for (int i = 0; i < m_Shown.Length; i++)
                m_Shown[i] = -1;
            Place();
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            m_IsDragging = true;
            m_DragStart = eventData.position.y;
            m_OffsetAtDragStart = m_LastOffset = Offset;
        }

        public void OnDrag(PointerEventData eventData)
        {
            float dragged = eventData.position.y - m_DragStart;
            Offset = Clamp(m_OffsetAtDragStart + (IsFromBottom ? -dragged : dragged));
            Place();
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            m_IsDragging = false;
            if (Page > 0f)
                m_SnapTo = Clamp(Mathf.Round(Offset / Page) * Page);
        }

        private float Clamp(float offset) => Mathf.Clamp(offset, 0f, Mathf.Max(0f, Count * m_CellHeight - m_ViewHeight));

        private void LateUpdate()
        {
            if (m_IsDragging)
            {
                // ScrollRect와 같은 식.
                m_Velocity = Mathf.Lerp(m_Velocity, (Offset - m_LastOffset) / Time.unscaledDeltaTime, Time.unscaledDeltaTime * 10f);
                m_LastOffset = Offset;
                return;
            }
            m_Velocity *= Mathf.Pow(Remaining, Time.unscaledDeltaTime);
            if (Page > 0f)
                Offset = Mathf.MoveTowards(Offset, m_SnapTo, m_ViewHeight * 5f * Time.unscaledDeltaTime);
            else if (HasInertia && Mathf.Abs(m_Velocity) >= 10f)
                Offset = Clamp(Offset + m_Velocity * Time.unscaledDeltaTime);
            else
                return;
            Place();
        }

        private void Place()
        {
            int first = Mathf.FloorToInt(Offset / m_CellHeight);
            for (int i = first; i < first + m_Cells.Length; i++)
            {
                int slot = IsInPlace ? i - first : i % m_Cells.Length;
                float y = IsInPlace ? -slot * m_CellHeight : IsFromBottom ? (i + 1) * m_CellHeight - m_ViewHeight - Offset : Offset - i * m_CellHeight;
                m_Cells[slot].gameObject.SetActive(i < Count);
                m_Cells[slot].anchoredPosition = new Vector2(0f, y);
                if (i >= Count || m_Shown[slot] == i)
                    continue;
                m_Shown[slot] = i;
                Bind(m_Cells[slot], i);
            }
        }
    }
}
