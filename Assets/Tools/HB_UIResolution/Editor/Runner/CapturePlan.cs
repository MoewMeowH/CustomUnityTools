using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>찍을 것 하나 = 언어 × 대상 UI × (화면 또는 전환 쌍) × 방식.</summary>
    internal sealed class CaptureItem
    {
        /// <summary>실행 안에서 유일하고 실행이 바뀌어도 같은 키 (이어 하기 · 2b 비교 키).</summary>
        public string Key;
        public string Mode;
        public string Locale;
        public UiTarget Target;
        public string DataMemo;
        /// <summary>찍는 화면 (②면 바꾼 뒤 화면)</summary>
        public DisplaySpec To;
        /// <summary>②에서 UI를 연 화면. ①이면 null</summary>
        public DisplaySpec From;
        /// <summary>찍는 조건의 해시. 프리셋 · 기기 정의 · 대상 열기 순서가 바뀌면 달라져 이어 하기가 다시 찍는다.</summary>
        public string InputHash;
        /// <summary>②의 비교 기준이 되는 ① 항목 키</summary>
        public string BaselineKey;
        /// <summary>②의 비교 기준으로 계획이 자동으로 넣은 ① 항목</summary>
        public bool AddedAsBaseline;
    }

    internal sealed class CapturePlan
    {
        public DriverKind Driver;
        public bool RatioSweep;
        public readonly List<CaptureItem> Items = new List<CaptureItem>();
        public string PlanHash;

        /// <summary>
        /// 프로필 · 훅 대상으로 계획을 만든다. 순서 = 언어 → 화면 → UI (①), 그다음 언어 → 전환 쌍 → UI (②) — 화면 전환 횟수를 줄인다.
        /// 문제가 있으면 <paramref name="errors"/>에 쌓고 null.
        /// </summary>
        internal static CapturePlan Build(UIResolutionProfile profile, IReadOnlyList<UiTarget> hookTargets, DriverKind driver, bool ratioSweep, List<string> errors, string hookType = "")
        {
            if (profile == null)
            {
                errors.Add("프로필이 없다.");
                return null;
            }
            if (ratioSweep && driver != DriverKind.GameView)
            {
                errors.Add("비율 훑기는 Game 뷰 드라이버에서만 한다.");
                return null;
            }

            List<UiTarget> targets = SelectTargets(profile, hookTargets, errors);
            var specs = new Dictionary<string, DisplaySpec>();
            var plan = new CapturePlan { Driver = driver, RatioSweep = ratioSweep };

            List<UIResolutionProfile.LocalePlan> locales = profile.localePlans != null && profile.localePlans.Count > 0
                ? profile.localePlans
                : new List<UIResolutionProfile.LocalePlan> { AllOf(profile) };

            var keys = new HashSet<string>();
            foreach (UIResolutionProfile.LocalePlan lp in locales)
            {
                string locale = lp.localeId ?? string.Empty;
                var presetIds = new List<string>();
                var transitionIds = new List<string>();
                if (ratioSweep)
                {
                    foreach (Vector2Int size in profile.ratioSweepSizes)
                        presetIds.Add(SweepId(size));
                }
                else
                {
                    presetIds.AddRange(lp.presetIds ?? new List<string>());
                    transitionIds.AddRange(lp.transitionIds ?? new List<string>());
                }

                // ②의 기준 ①이 없으면 넣는다 (같은 실행 · 같은 조건에서만 비교한다).
                foreach (string tid in transitionIds)
                {
                    UIResolutionProfile.Transition tr = profile.FindTransition(tid);
                    if (tr == null)
                        errors.Add($"[{locale}] 전환 쌍 '{tid}'이 프로필에 없다.");
                    else if (!presetIds.Contains(tr.toPresetId))
                        presetIds.Add(tr.toPresetId);
                }

                foreach (string pid in presetIds)
                {
                    DisplaySpec spec = ResolveSpec(profile, pid, driver, specs, errors);
                    if (spec == null)
                        continue;
                    bool auto = !ratioSweep && (lp.presetIds == null || !lp.presetIds.Contains(pid)) && profile.localePlans != null && profile.localePlans.Count > 0;
                    foreach (UiTarget t in targets)
                        Add(plan, keys, errors, NewItem(profile, CaptureMode.OpenAfterResize, locale, t, null, spec, driver, auto, hookType));
                }

                foreach (string tid in transitionIds)
                {
                    UIResolutionProfile.Transition tr = profile.FindTransition(tid);
                    if (tr == null)
                        continue;
                    DisplaySpec from = ResolveSpec(profile, tr.fromPresetId, driver, specs, errors);
                    DisplaySpec to = ResolveSpec(profile, tr.toPresetId, driver, specs, errors);
                    if (from == null || to == null)
                        continue;
                    foreach (UiTarget t in targets)
                    {
                        CaptureItem item = NewItem(profile, CaptureMode.ResizeWhileOpen, locale, t, from, to, driver, false, hookType);
                        item.BaselineKey = ItemKey(CaptureMode.OpenAfterResize, locale, t.Id, null, to.PresetId);
                        Add(plan, keys, errors, item);
                    }
                }
            }

            if (plan.Items.Count == 0)
                errors.Add("찍을 항목이 없다 (프리셋 · 대상 선택을 확인한다).");
            if (errors.Count > 0)
                return null;

            var sb = new StringBuilder();
            sb.Append(ResultSchema.Version).Append('|').Append(driver).Append('|').Append(ratioSweep);
            foreach (CaptureItem i in plan.Items)
                sb.Append('\n').Append(i.Key).Append('=').Append(i.InputHash);
            plan.PlanHash = ResultWriter.Sha256(sb.ToString());
            return plan;
        }

        internal static string ItemKey(string mode, string locale, string targetId, string fromPresetId, string toPresetId) =>
            mode + "|" + (string.IsNullOrEmpty(locale) ? "-" : locale) + "|" + targetId + "|" + (string.IsNullOrEmpty(fromPresetId) ? toPresetId : fromPresetId + ">" + toPresetId);

        private static void Add(CapturePlan plan, HashSet<string> keys, List<string> errors, CaptureItem item)
        {
            if (!keys.Add(item.Key))
                return; // 같은 언어 계획에 같은 화면이 두 번 들어간 경우 — 한 번만 찍는다.
            plan.Items.Add(item);
        }

        private static CaptureItem NewItem(UIResolutionProfile profile, string mode, string locale, UiTarget t, DisplaySpec from, DisplaySpec to, DriverKind driver, bool addedAsBaseline, string hookType)
        {
            var item = new CaptureItem
            {
                Mode = mode,
                Locale = locale,
                Target = t,
                DataMemo = MemoFor(profile, t),
                From = from,
                To = to,
                AddedAsBaseline = addedAsBaseline,
                Key = ItemKey(mode, locale, t.Id, from?.PresetId, to.PresetId),
            };
            var sb = new StringBuilder();
            // 훅이 바뀌면 같은 대상 id라도 다른 UI일 수 있어 다시 찍는다.
            sb.Append(ResultSchema.Version).Append('|').Append(hookType).Append('|').Append(driver).Append('|').Append(mode).Append('|').Append(locale)
              .Append('|').Append(t.Id).Append('|').Append(string.Join(">", t.OpenChain))
              .Append('|').Append(Signature(from)).Append('|').Append(Signature(to));
            item.InputHash = ResultWriter.Sha256(sb.ToString());
            return item;
        }

        private static string Signature(DisplaySpec s) =>
            s == null ? "-" : $"{s.PresetId},{s.Width}x{s.Height},{s.DeviceGuid},{s.ScreenIndex},{s.DefinitionHash}";

        private static List<UiTarget> SelectTargets(UIResolutionProfile profile, IReadOnlyList<UiTarget> hookTargets, List<string> errors)
        {
            var result = new List<UiTarget>();
            var ids = new HashSet<string>();
            if (hookTargets == null)
            {
                errors.Add("훅이 대상 목록을 주지 않았다.");
                return result;
            }
            foreach (UiTarget t in hookTargets)
            {
                if (t == null)
                    continue;
                if (!ids.Add(t.Id))
                {
                    errors.Add($"훅 대상 id가 겹친다: {t.Id}");
                    continue;
                }
                if (profile.targetIds == null || profile.targetIds.Count == 0 || profile.targetIds.Contains(t.Id))
                    result.Add(t);
            }
            if (profile.targetIds != null)
            {
                foreach (string id in profile.targetIds)
                {
                    if (!ids.Contains(id))
                        errors.Add($"프로필의 대상 '{id}'를 훅이 모른다.");
                }
            }
            return result;
        }

        private static string MemoFor(UIResolutionProfile profile, UiTarget t)
        {
            if (profile.targetNotes != null)
            {
                foreach (UIResolutionProfile.TargetNote n in profile.targetNotes)
                {
                    if (n != null && n.targetId == t.Id && !string.IsNullOrEmpty(n.dataMemo))
                        return n.dataMemo;
                }
            }
            return t.DataMemo;
        }

        private static UIResolutionProfile.LocalePlan AllOf(UIResolutionProfile profile)
        {
            var lp = new UIResolutionProfile.LocalePlan { localeId = string.Empty };
            foreach (UIResolutionProfile.Preset p in profile.presets)
                lp.presetIds.Add(p.id);
            foreach (UIResolutionProfile.Transition t in profile.transitions)
                lp.transitionIds.Add(t.id);
            return lp;
        }

        internal static string SweepId(Vector2Int size) => $"sweep_{size.x}x{size.y}";

        private static DisplaySpec ResolveSpec(UIResolutionProfile profile, string presetId, DriverKind driver, Dictionary<string, DisplaySpec> cache, List<string> errors)
        {
            if (string.IsNullOrEmpty(presetId))
            {
                errors.Add("빈 프리셋 id");
                return null;
            }
            if (cache.TryGetValue(presetId, out DisplaySpec cached))
                return cached;

            DisplaySpec spec = presetId.StartsWith("sweep_", StringComparison.Ordinal) && profile.FindPreset(presetId) == null
                ? SweepSpec(presetId, profile, errors)
                : PresetSpec(profile.FindPreset(presetId), presetId, driver, errors);
            if (spec != null)
            {
                if (spec.Width <= 0 || spec.Height <= 0)
                {
                    errors.Add($"프리셋 '{presetId}': 크기가 없다");
                    spec = null;
                }
                else if (spec.Height < spec.Width)
                {
                    errors.Add($"프리셋 '{presetId}': 가로 화면 {spec.Width}x{spec.Height} (세로 전용)");
                    spec = null;
                }
            }
            cache[presetId] = spec;
            return spec;
        }

        private static DisplaySpec SweepSpec(string presetId, UIResolutionProfile profile, List<string> errors)
        {
            foreach (Vector2Int size in profile.ratioSweepSizes)
            {
                if (SweepId(size) == presetId)
                    return new DisplaySpec { PresetId = presetId, Width = size.x, Height = size.y };
            }
            errors.Add($"비율 훑기 크기를 찾지 못했다: {presetId}");
            return null;
        }

        private static DisplaySpec PresetSpec(UIResolutionProfile.Preset preset, string presetId, DriverKind driver, List<string> errors)
        {
            if (preset == null)
            {
                errors.Add($"프리셋 '{presetId}'이 프로필에 없다.");
                return null;
            }
            var spec = new DisplaySpec { PresetId = preset.id, Width = preset.width, Height = preset.height, ScreenIndex = preset.screenIndex };
            if (preset.device == null)
            {
                if (driver == DriverKind.DeviceSimulator)
                {
                    errors.Add($"프리셋 '{presetId}': Device Simulator 드라이버에는 .device 에셋이 필요하다.");
                    return null;
                }
                return spec;
            }

            string path = AssetDatabase.GetAssetPath(preset.device);
            if (!path.EndsWith(".device", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"프리셋 '{presetId}': .device 에셋이 아니다 ({path})");
                return null;
            }
            spec.DeviceAssetPath = path;
            spec.DeviceGuid = AssetDatabase.AssetPathToGUID(path);
            spec.DefinitionHash = ResultWriter.Sha256(File.ReadAllBytes(path));
            // Game 뷰에서 폭 · 높이를 적어 두었으면 기기 파일을 볼 필요가 없다.
            if (driver == DriverKind.GameView && spec.Width > 0 && spec.Height > 0)
                return spec;
            if (!DeviceFile.TryRead(path, out _, out SimulatorScreenInfo[] screens, out string readError))
            {
                errors.Add($"프리셋 '{presetId}': 기기 정의를 읽지 못했다 ({path}): {readError}");
                return null;
            }
            if (preset.screenIndex < 0 || preset.screenIndex >= screens.Length)
            {
                errors.Add($"프리셋 '{presetId}': 화면 번호 {preset.screenIndex}가 없다 (화면 {screens.Length}개)");
                return null;
            }
            SimulatorScreenInfo screen = screens[preset.screenIndex];
            if (driver == DriverKind.DeviceSimulator || spec.Width <= 0 || spec.Height <= 0)
            {
                spec.Width = screen.Width;
                spec.Height = screen.Height;
            }
            if (driver == DriverKind.DeviceSimulator)
            {
                spec.HasExpectedSafeArea = screen.HasPortraitSafeArea;
                spec.ExpectedSafeArea = screen.PortraitSafeArea;
            }
            return spec;
        }
    }
}
