using System;
using System.IO;
using UnityEditor;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 모은 심볼 폴더를 프로필 CustomEntries[HB.Symbols.CopyTo] 경로 아래로 복사한다 (공유 폴더 · Google Drive for desktop 폴더).
    /// 산출물은 이미 나온 뒤라 실패해도 빌드를 멈추지 않고 경고로 남긴다 (Jenkins UNSTABLE).
    /// </summary>
    public class PostBuildStep_SymbolsCopyToFolder : IPostBuildStep
    {
        // 클래스 이름이 바뀌어도 프로필의 비활성 목록이 깨지지 않도록 ID를 고정한다 (파생 클래스도 같은 ID를 이어받음)
        public virtual string StepId => "HB.CustomBuild.Editor.PostBuildStep_SymbolsCopyToFolder";
        public virtual int ExecutionOrder => 120;
        public virtual string StepName => "Android 크래시 심볼 폴더 복사 (HB.Symbols.CopyTo)";

        public virtual bool IsActive(BuildContext context) =>
            context.Target == BuildTarget.Android && !string.IsNullOrWhiteSpace(context.GetCustomData<string>(SymbolsKeys.COPY_TO));

        public virtual void OnPostBuild(BuildContext context)
        {
            string source = context.GetCustomData<string>(SymbolsKeys.FOLDER);
            if (source == null)
            {
                BuildHelper.Log("[Symbols] No collected symbols. Skipping copy.");
                return;
            }

            string root = context.GetCustomData<string>(SymbolsKeys.COPY_TO).Trim();
            try
            {
                root = BuildHelper.ResolveProjectRelativePath(root);
                string destination = SymbolsCollector.GetUniqueFolder(Path.Combine(root, Path.GetFileName(source)));
                CopyDirectory(source, destination);
                BuildHelper.Log($"[Symbols] Copied symbols -> {destination}");
            }
            catch (Exception ex)
            {
                context.AddWarning($"[Symbols] Failed to copy symbols to '{root}'. The build output is fine; copy '{source}' by hand. {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary> manifest.json은 마지막에 복사한다 (manifest가 있으면 다 복사된 보관본) </summary>
        internal static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            string manifest = null;
            foreach (string file in Directory.GetFiles(source))
            {
                if (Path.GetFileName(file) == SymbolsKeys.MANIFEST_FILE)
                {
                    manifest = file;
                    continue;
                }
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            if (manifest != null)
                File.Copy(manifest, Path.Combine(destination, SymbolsKeys.MANIFEST_FILE));
        }
    }
}
