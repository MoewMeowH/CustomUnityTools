using System;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// symbols.zip을 BuildOutput/Android/Symbols/&lt;산출물 이름&gt;/로 모으고 manifest.json(BuildId · 버전 · 커밋)을 쓴다.
    /// 모은 폴더는 CustomData[SymbolsKeys.FOLDER]로 뒤 스텝(복사 · 업로드 · 직접 짠 보관 스텝)에 넘긴다.
    /// </summary>
    public class PostBuildStep_CollectSymbols : IPostBuildStep
    {
        // 클래스 이름이 바뀌어도 프로필의 비활성 목록이 깨지지 않도록 ID를 고정한다 (파생 클래스도 같은 ID를 이어받음)
        public virtual string StepId => "HB.CustomBuild.Editor.PostBuildStep_CollectSymbols";
        public virtual int ExecutionOrder => 110;
        public virtual string StepName => "Android 크래시 심볼 모으기 (Symbols/<산출물 이름>/)";

        public virtual bool IsActive(BuildContext context) => context.Target == BuildTarget.Android;

        public virtual void OnPostBuild(BuildContext context)
        {
            DateTime started = context.Report.summary.buildStartedAt;
            if (started.Kind == DateTimeKind.Local)
                started = started.ToUniversalTime();

            var manifest = new SymbolsManifest
            {
                productName = Application.productName,
                version = context.Version,
                versionCode = context.VersionCode,
                buildType = context.BuildType.ToString(),
                sourceRevision = context.SourceRevision ?? string.Empty,
                jenkinsBuildNumber = context.JenkinsBuildNumber ?? string.Empty,
                unityVersion = Application.unityVersion,
                symbolLevel = AndroidDebugSymbols.Level,
            };

            string folder;
            try
            {
                folder = SymbolsCollector.Collect(context.PlayerOptions.locationPathName, started, manifest);
            }
            catch (Exception ex)
            {
                // 산출물은 이미 나온 뒤라 빌드를 실패로 만들지 않는다 (복사 · 업로드와 같이 경고)
                context.AddWarning($"[Symbols] Failed to collect symbols. The build output is fine; keep the symbols.zip next to it by hand. {ex.GetType().Name}: {ex.Message}");
                return;
            }
            if (folder == null)
            {
                string message = $"[Symbols] No symbols.zip from this build (symbol level {manifest.symbolLevel}). Nothing to collect.";
                // 프로필이 수준을 정했는데 zip이 없으면 심볼이 조용히 빠진 것
                if (context.AndroidSymbolLevel != EAndroidSymbolLevel.ProjectSetting)
                    context.AddWarning(message);
                else
                    BuildHelper.Log(message);
                return;
            }

            context.SetCustomData(SymbolsKeys.FOLDER, folder);
            BuildHelper.Log($"[Symbols] Collected {manifest.symbolsZip} ({manifest.libraries.Count} libraries) -> {folder}");
        }
    }
}
