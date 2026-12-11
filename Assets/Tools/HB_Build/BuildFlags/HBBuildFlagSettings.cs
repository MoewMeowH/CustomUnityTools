using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 프로젝트의 빌드 플래그 정의 (이름 · 켜면 넣을 심볼). 정의는 이 에셋의 Inspector에서 편집하고,
    /// 프로필은 플래그마다 기본값만 가진다 (Build Manager 창). CLI -buildFlags · Jenkins FLAG_&lt;이름&gt;이 값을 덮어쓴다.
    /// </summary>
    [CreateAssetMenu(fileName = "BuildFlagSettings", menuName = "HB_Build/Build Flag Settings", order = 54)]
    public class HBBuildFlagSettings : ScriptableObject
    {
        [Serializable]
        public class Flag
        {
            [Tooltip("플래그 이름 (영문자로 시작, 영문 · 숫자 · _). CLI -buildFlags와 Jenkins 파라미터 FLAG_<이름>에 그대로 쓰인다")]
            public string Name;

            [Tooltip("켜면 넣을 Scripting Define Symbol (비우면 심볼 없이 값만 — 커스텀 스텝이 context.GetFlag로 읽음)")]
            public string Symbol;

            [Tooltip("설명 (Build Manager 창 · Jenkins 파라미터 설명)")]
            public string Description;
        }

        [SerializeField] private List<Flag> m_Flags = new List<Flag>();

        public IReadOnlyList<Flag> Flags => m_Flags;

        // \z: $는 끝 줄바꿈 앞에서도 맞는다
        private static readonly Regex s_Name = new Regex(@"^[A-Za-z][A-Za-z0-9_]*\z");
        private static readonly Regex s_Symbol = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*\z");

        internal static bool IsValidName(string name) => name != null && s_Name.IsMatch(name);

        /// <summary>
        /// 정의 오류 (이름 · 심볼 형식, 이름 중복(대소문자 무시) · 심볼 중복, 툴 심볼과 같은 심볼). 오류가 있으면 모든 빌드가 실패한다
        /// </summary>
        internal static List<string> ValidateDefinitions(IReadOnlyList<Flag> flags, IReadOnlyCollection<string> toolSymbols)
        {
            var errors = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var symbols = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < flags.Count; i++)
            {
                var f = flags[i];
                string name = f?.Name?.Trim();
                string symbol = f?.Symbol?.Trim();
                string label = $"#{i} '{name}'";
                if (!IsValidName(name))
                    errors.Add($"{label}: name must start with a letter and contain only letters, digits and _");
                else if (!names.Add(name))
                    errors.Add($"{label}: duplicate name (names are case-insensitive)");

                if (string.IsNullOrEmpty(symbol)) continue;
                if (!s_Symbol.IsMatch(symbol))
                    errors.Add($"{label}: symbol '{symbol}' is not a valid scripting define symbol");
                else if (!symbols.Add(symbol))
                    errors.Add($"{label}: symbol '{symbol}' is used by another flag");
                else if (toolSymbols != null && toolSymbols.Contains(symbol))
                    errors.Add($"{label}: symbol '{symbol}' belongs to a tool (set it in Build Manager > Tool Symbols)");
            }
            return errors;
        }
    }
}
