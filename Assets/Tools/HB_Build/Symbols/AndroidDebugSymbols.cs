using System;
using System.Linq;
using System.Reflection;

namespace HB.CustomBuild.Editor
{
    /// <summary> 프로필의 Android 심볼 수준. ProjectSetting이면 수준은 프로젝트 설정 그대로 두고 형식에 Zip만 더한다 </summary>
    public enum EAndroidSymbolLevel
    {
        ProjectSetting,
        SymbolTable,
        Full,
    }

    /// <summary>
    /// UnityEditor.Android.UserBuildSettings.DebugSymbols(level · format)를 리플렉션으로 읽고 쓴다.
    /// 이 API는 Android 모듈 어셈블리에 있어, 직접 참조하면 Android 모듈이 없는 에디터에서 패키지가 컴파일되지 않는다.
    /// 6000.3 · 7000.0 모두 같은 이름 (EditorUserBuildSettings.androidCreateSymbols는 폐기 예정).
    /// </summary>
    internal static class AndroidDebugSymbols
    {
        private const string DEBUG_SYMBOLS_TYPE = "UnityEditor.Android.UserBuildSettings+DebugSymbols, UnityEditor.Android.Extensions";

        public const string FORMAT_ZIP = "Zip";

        /// <summary> Android 모듈이 있어 API를 찾았는지 </summary>
        public static bool IsAvailable => GetProperty("level") != null && GetProperty("format") != null;

        public static string Level
        {
            get => GetValue("level");
            set => SetValue("level", value);
        }

        /// <summary>
        /// 형식은 비트 묶음인데 열거형에 [Flags]가 없어 ToString이 "3"이 된다. "Zip, IncludeInBundle"처럼 이름으로 돌려준다
        /// (Enum.Parse는 [Flags]가 없어도 쉼표로 이은 이름을 합쳐 읽으므로 되돌리기에 그대로 쓸 수 있다)
        /// </summary>
        public static string Format
        {
            get
            {
                var property = RequireProperty("format");
                long value = Convert.ToInt64(property.GetValue(null));
                var flags = Enum.GetValues(property.PropertyType).Cast<object>()
                    .Where(flag => Convert.ToInt64(flag) != 0 && (value & Convert.ToInt64(flag)) == Convert.ToInt64(flag)).ToArray();
                long covered = flags.Aggregate(0L, (bits, flag) => bits | Convert.ToInt64(flag));
                // 이름으로 다 덮이지 않으면(0 · 모르는 비트) 숫자 그대로 — 되돌릴 때 비트를 잃지 않게
                return covered != value || flags.Length == 0 ? property.GetValue(null).ToString() : string.Join(", ", flags.Select(flag => flag.ToString()));
            }
            set => SetValue("format", value);
        }

        /// <summary> 형식은 비트 묶음(Zip · IncludeInBundle · LegacyExtensions)이라 지금 값에 flag만 더한다 (프로젝트의 IncludeInBundle을 빼지 않게) </summary>
        public static void AddFormat(string flag)
        {
            var property = RequireProperty("format");
            long current = Convert.ToInt64(property.GetValue(null));
            long added = Convert.ToInt64(Enum.Parse(property.PropertyType, flag));
            property.SetValue(null, Enum.ToObject(property.PropertyType, current | added));
        }

        private static PropertyInfo GetProperty(string name) =>
            Type.GetType(DEBUG_SYMBOLS_TYPE)?.GetProperty(name, BindingFlags.Public | BindingFlags.Static);

        private static PropertyInfo RequireProperty(string name) =>
            GetProperty(name) ?? throw BuildHelper.ThrowError(
                $"Android debug symbol setting '{name}' was not found ({DEBUG_SYMBOLS_TYPE}). Install the Android Build Support module for this editor.");

        private static string GetValue(string name) => RequireProperty(name).GetValue(null)?.ToString();

        private static void SetValue(string name, string value)
        {
            var property = RequireProperty(name);
            property.SetValue(null, Enum.Parse(property.PropertyType, value));
        }
    }
}
