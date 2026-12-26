using System;
using HB.UIResolution.Flow;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace HB.UIResolution.Editor.Flow
{
    /// <summary>플로우 한 줄을 보이고 고치는 노드.</summary>
    internal sealed class FlowNode : Node
    {
        internal enum Mark
        {
            None,
            Running,
            Passed,
            Failed,
        }

        internal const float Width = 230f;
        private const float k_ShotHeight = 200f;
        private static readonly Color k_Broken = new Color(0.5f, 0.43f, 0.08f);
        private static readonly Color k_Running = new Color(0.72f, 0.42f, 0.05f);
        private static readonly Color k_Passed = new Color(0.16f, 0.38f, 0.21f);
        private static readonly Color k_Failed = new Color(0.55f, 0.15f, 0.15f);

        private readonly Label m_Comment = Note("comment", new Color(0.6f, 0.6f, 0.6f));
        private readonly Label m_Message = Note("message", new Color(1f, 0.62f, 0.5f));
        private readonly Label m_Hints = Note("hints", new Color(1f, 0.82f, 0.4f));
        private readonly Image m_Shot = new Image { name = "shot", scaleMode = ScaleMode.ScaleToFit };
        private readonly TextField m_First;
        private readonly TextField m_Second;
        private FlowItem m_Item;

        /// <summary>칸은 Enter를 치거나 포커스를 잃어야 확정된다.</summary>
        internal bool IsTyping => m_First.text != m_First.value || m_Second.text != m_Second.value;

        internal Port In { get; }
        internal Port Out { get; }

        /// <summary>칸을 고쳤다. 이 줄의 새 글을 준다.</summary>
        internal event Action<FlowNode, string> Edited;
        /// <summary>칸을 고치려고 눌렀다.</summary>
        internal event Action<FlowNode> FieldFocused;

        internal FlowNode()
        {
            style.width = Width;
            capabilities &= ~(Capabilities.Collapsible | Capabilities.Copiable);
            titleButtonContainer.style.display = DisplayStyle.None;
            topContainer.style.display = DisplayStyle.None;
            In = CreatePort(Direction.Input);
            Out = CreatePort(Direction.Output);
            titleContainer.Insert(0, In);
            titleContainer.Add(Out);
            In.style.alignSelf = Out.style.alignSelf = Align.Center;
            Out.style.marginLeft = StyleKeyword.Auto; // 제목은 왼쪽에

            mainContainer.Insert(0, m_Comment);
            m_First = AddField("first");
            m_Second = AddField("second");
            extensionContainer.Add(m_Message);
            m_Shot.style.height = k_ShotHeight;
            extensionContainer.Add(m_Shot);
            extensionContainer.Add(m_Hints);
            RefreshExpandedState();
        }

        private static Label Note(string name, Color color)
        {
            var label = new Label { name = name, enableRichText = false }; // 이유에 게임 글자의 <태그>가 그대로 들어온다
            label.style.color = color;
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.paddingLeft = label.style.paddingRight = 6f;
            label.style.paddingTop = label.style.paddingBottom = 3f;
            return label;
        }

        /// <summary>선은 차례를 보여 주기만 하므로 손으로 잇지 못하게 한다.</summary>
        private Port CreatePort(Direction direction)
        {
            Port port = InstantiatePort(Orientation.Horizontal, direction, Port.Capacity.Single, typeof(bool));
            port.portName = string.Empty;
            port.pickingMode = PickingMode.Ignore;
            port.Query().ForEach(e => e.pickingMode = PickingMode.Ignore);
            return port;
        }

        private TextField AddField(string name)
        {
            var field = new TextField(" ") { name = name, isDelayed = true };
            field.labelElement.style.minWidth = 34f;
            field.RegisterValueChangedCallback(e =>
            {
                // 칸 이름(label)을 바꿔도 같은 이벤트가 올라온다.
                if (e.target == field)
                    Commit();
            });
            field.RegisterCallback<FocusInEvent>(_ => FieldFocused?.Invoke(this));
            // 칸 안에서 글자를 끌어 고를 때 노드가 끌려가지 않게.
            field.RegisterCallback<MouseDownEvent>(e => e.StopPropagation());
            extensionContainer.Add(field);
            return field;
        }

        private void Commit()
        {
            // 여러 줄을 붙여 넣어도 파일의 줄이 늘지 않게.
            string first = FlowRunner.OneLine(m_First.value), second = FlowRunner.OneLine(m_Second.value);
            Edited?.Invoke(this, m_Item.Step == null ? first.Trim() : FlowScript.Format(m_Item.Step.Command, first, second));
        }

        internal void Bind(FlowItem item, int index)
        {
            m_Item = item;
            FlowStep step = item.Step;
            title = $"{index + 1}   {(step == null ? "잘못된 줄" : step.Command.ToString().ToLowerInvariant())}";
            SetText(m_Comment, item.Comment);
            bool isShot = step != null && step.Command == FlowCommand.Shot;
            bool isText = step != null && step.Command == FlowCommand.Text;
            SetField(m_First, step == null ? "줄" : isShot ? "이름" : "경로", step == null ? item.Source : isShot ? step.ShotName : step.Path.Text);
            SetField(m_Second, isShot ? "볼 것" : "글자", step == null ? string.Empty : step.Value);
            SetVisible(m_Second, isShot || isText);
        }

        internal void SetResult(Mark mark, string message, FlowShot shot, Texture2D texture)
        {
            titleContainer.style.backgroundColor =
                m_Item.Step == null ? k_Broken :
                mark == Mark.Running ? k_Running :
                mark == Mark.Passed ? k_Passed :
                mark == Mark.Failed ? k_Failed : new StyleColor(StyleKeyword.Null);
            SetText(m_Message, m_Item.Error ?? message);
            m_Shot.image = texture;
            SetVisible(m_Shot, shot != null);
            int hints = shot?.hints.Length ?? 0;
            SetText(m_Hints, hints == 0 ? null : $"힌트 {hints}개");
            m_Hints.tooltip = hints == 0 ? null : string.Join("\n", Array.ConvertAll(shot.hints, h => $"{h.type} · {h.elementKey} ({h.detail})"));
        }

        internal void FocusSecondField() => m_Second.Focus();

        private static void SetField(TextField field, string label, string value)
        {
            field.label = label;
            field.SetValueWithoutNotify(value);
            field.tooltip = value;
        }

        private static void SetText(Label label, string text)
        {
            label.text = text;
            SetVisible(label, !string.IsNullOrEmpty(text));
        }

        private static void SetVisible(VisualElement element, bool visible) => element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
        {
            // 기본 항목(선 끊기)은 쓰지 않는다.
        }
    }
}
