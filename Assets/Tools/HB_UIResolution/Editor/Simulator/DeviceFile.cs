using System;
using System.IO;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>Device Simulator 기기 하나의 화면 정의 (세로 방향 값).</summary>
    internal readonly struct SimulatorScreenInfo
    {
        public readonly int Width;
        public readonly int Height;
        public readonly bool HasPortraitSafeArea;
        public readonly Rect PortraitSafeArea;

        public SimulatorScreenInfo(int width, int height, bool hasPortraitSafeArea, Rect portraitSafeArea)
        {
            Width = width;
            Height = height;
            HasPortraitSafeArea = hasPortraitSafeArea;
            PortraitSafeArea = portraitSafeArea;
        }
    }

    /// <summary>
    /// <c>.device</c> 파일(JSON)을 직접 읽는다 — Device Simulator internal API 없이도 화면 크기를 알 수 있게
    /// (Game 뷰 대비책이 Simulator가 깨진 버전에서도 같은 프로필로 돌아야 한다).
    /// </summary>
    internal static class DeviceFile
    {
        [Serializable]
        private sealed class DeviceJson
        {
            public string friendlyName;
            public ScreenJson[] screens;
        }

        [Serializable]
        private sealed class ScreenJson
        {
            public int width;
            public int height;
            public OrientationJson[] orientations;
        }

        [Serializable]
        private sealed class OrientationJson
        {
            public int orientation;
            public RectJson safeArea;
        }

        [Serializable]
        private sealed class RectJson
        {
            public float x;
            public float y;
            public float width;
            public float height;
        }

        /// <summary>프로젝트 기준 경로(Assets/…)의 .device를 읽는다. 형식이 맞지 않으면 false와 이유.</summary>
        internal static bool TryRead(string assetPath, out string friendlyName, out SimulatorScreenInfo[] screens, out string error)
        {
            friendlyName = null;
            screens = null;
            error = null;
            DeviceJson device;
            try
            {
                device = JsonUtility.FromJson<DeviceJson>(File.ReadAllText(assetPath));
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
            if (device == null || device.screens == null || device.screens.Length == 0)
            {
                error = "screens가 없다";
                return false;
            }
            friendlyName = device.friendlyName;
            screens = new SimulatorScreenInfo[device.screens.Length];
            for (int i = 0; i < screens.Length; i++)
            {
                ScreenJson s = device.screens[i];
                if (s == null || s.width <= 0 || s.height <= 0)
                {
                    error = $"화면 {i}의 크기가 없다";
                    return false;
                }
                screens[i] = new SimulatorScreenInfo(s.width, s.height, false, default);
                if (s.orientations == null)
                    continue;
                foreach (OrientationJson o in s.orientations)
                {
                    if (o != null && o.orientation == (int)ScreenOrientation.Portrait && o.safeArea != null)
                    {
                        screens[i] = new SimulatorScreenInfo(s.width, s.height, true, new Rect(o.safeArea.x, o.safeArea.y, o.safeArea.width, o.safeArea.height));
                        break;
                    }
                }
            }
            return true;
        }
    }
}
