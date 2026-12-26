using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// 플로우가 도는 동안만 쓰는 가상 터치. 만들 때 입력 설정을 바꾸고 <see cref="Dispose"/>에서 모두 되돌린다.
    /// <list type="bullet">
    /// <item>Game 뷰에 포커스가 없어도 눌리게: <c>AllDeviceInputAlwaysGoesToGameView</c>와 <c>IgnoreFocus</c>가 둘 다 있어야 한다 (6000.3 실측, 하나만으로는 안 눌림).</item>
    /// <item>창이 뒤에 있어도 프레임이 돌게: <c>runInBackground</c>.</item>
    /// <item>다른 마우스 · 펜 · 터치 장치는 끈다. 마우스가 움직이기만 해도 uGUI가 터치 대신 마우스를 따라가 클릭이 사라진다 (6000.3 실측).</item>
    /// </list>
    /// </summary>
    internal sealed class FlowInput : IDisposable
    {
        private readonly InputSettings m_Settings;
        private readonly InputSettings.BackgroundBehavior m_BackgroundBehavior;
        private readonly InputSettings.EditorInputBehaviorInPlayMode m_EditorBehavior;
        private readonly bool m_RunInBackground;
        private readonly List<InputDevice> m_Disabled = new List<InputDevice>();
        private readonly List<InputDevice> m_OffWithoutFocus = new List<InputDevice>();
        private readonly Touchscreen m_Touch;
        private int m_TouchId;
        private Vector2 m_Position;
        private bool m_Disposed;

        internal FlowInput()
        {
            m_Settings = InputSystem.settings;
            m_BackgroundBehavior = m_Settings.backgroundBehavior;
            m_EditorBehavior = m_Settings.editorInputBehaviorInPlayMode;
            m_RunInBackground = Application.runInBackground;

            m_Settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            m_Settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            Application.runInBackground = true;
            foreach (InputDevice device in InputSystem.devices)
            {
                if (IsPointer(device) && !device.enabled && !Application.isFocused)
                    m_OffWithoutFocus.Add(device);
                DisableIfPointer(device);
            }
            m_Touch = InputSystem.AddDevice<Touchscreen>("HB QA Flow Touchscreen");
            InputSystem.onDeviceChange += OnDeviceChange;
        }

        /// <summary>누르기 시작한다. 돌려주는 값은 이 터치의 id.</summary>
        internal int Press(Vector2 position)
        {
            Queue(++m_TouchId, TouchPhase.Began, position);
            return m_TouchId;
        }

        internal void Move(Vector2 position) => Queue(m_TouchId, TouchPhase.Moved, position);

        /// <summary>마지막 자리에서 뗀다.</summary>
        internal void Release() => Queue(m_TouchId, TouchPhase.Ended, m_Position);

        /// <summary>게임이 읽은 상태로 아직 누르고 있는가. 보낸 터치는 다음 입력 업데이트에서야 반영된다.</summary>
        internal bool IsPressed => m_Touch.primaryTouch.press.isPressed;

        private void Queue(int id, TouchPhase phase, Vector2 position)
        {
            m_Position = position;
            InputSystem.QueueStateEvent(m_Touch, new TouchState { touchId = id, phase = phase, position = position, pressure = 1f });
        }

        private void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (change == InputDeviceChange.Added || change == InputDeviceChange.Reconnected || change == InputDeviceChange.Enabled)
                DisableIfPointer(device);
        }

        private void DisableIfPointer(InputDevice device)
        {
            if (device == m_Touch || !device.enabled || !IsPointer(device))
                return;
            InputSystem.DisableDevice(device);
            if (!m_Disabled.Contains(device))
                m_Disabled.Add(device);
        }

        private static bool IsPointer(InputDevice device) => device is Mouse || device is Pen || device is Touchscreen;

        public void Dispose()
        {
            if (m_Disposed)
                return;
            m_Disposed = true;
            InputSystem.onDeviceChange -= OnDeviceChange;
            if (m_Touch.added)
                InputSystem.RemoveDevice(m_Touch);
            foreach (InputDevice device in m_Disabled)
            {
                if (device.added)
                    InputSystem.EnableDevice(device);
            }
            m_Settings.backgroundBehavior = m_BackgroundBehavior;
            m_Settings.editorInputBehaviorInPlayMode = m_EditorBehavior;
            Application.runInBackground = m_RunInBackground;

            // 포커스가 없을 때 Input System은 장치를 잠시 끄고, 포커스가 돌아오면 켠다. IgnoreFocus인 동안 돌아온 포커스는 놓치므로 대신 켠다.
            // 아직 포커스가 없으면 Input System이 나중에 스스로 켠다.
            if (!Application.isFocused)
                return;
            foreach (InputDevice device in m_OffWithoutFocus)
            {
                if (device.added)
                    InputSystem.EnableDevice(device);
            }
        }
    }
}
