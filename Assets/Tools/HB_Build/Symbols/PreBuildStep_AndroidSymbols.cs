using UnityEditor;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// Android 빌드에서 크래시 심볼(symbols.zip)을 만들게 한다. 수준은 프로필 값, 형식은 지금 값에 Zip을 더한다. 빌드 끝에 원래 값으로 되돌린다.
    /// </summary>
    public class PreBuildStep_AndroidSymbols : IPreBuildStep
    {
        // 클래스 이름이 바뀌어도 프로필의 비활성 목록이 깨지지 않도록 ID를 고정한다 (파생 클래스도 같은 ID를 이어받음)
        public virtual string StepId => "HB.CustomBuild.Editor.PreBuildStep_AndroidSymbols";
        public virtual int ExecutionOrder => 31;
        public virtual string StepName => "Android 크래시 심볼 생성 (symbols.zip)";

        public virtual bool IsActive(BuildContext context) => context.Target == BuildTarget.Android;

        public virtual void OnPreBuild(BuildContext context)
        {
            string oldLevel = AndroidDebugSymbols.Level;
            string oldFormat = AndroidDebugSymbols.Format;
            context.RegisterRestore("Android debug symbols", () =>
            {
                AndroidDebugSymbols.Level = oldLevel;
                AndroidDebugSymbols.Format = oldFormat;
            });

            if (context.AndroidSymbolLevel != EAndroidSymbolLevel.ProjectSetting)
                AndroidDebugSymbols.Level = context.AndroidSymbolLevel.ToString();
            AndroidDebugSymbols.AddFormat(AndroidDebugSymbols.FORMAT_ZIP);
            BuildHelper.Log($"[Symbols] Android debug symbols: level={AndroidDebugSymbols.Level}, format={AndroidDebugSymbols.Format}");
        }
    }
}
