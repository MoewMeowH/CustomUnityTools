using System;
using System.Collections.Generic;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 심볼 폴더의 manifest.json (JsonUtility). 풀기 창(HB_CrashSymbolicator)이 같은 필드 이름으로 읽으니 이름을 바꾸지 않는다.
    /// </summary>
    [Serializable]
    public class SymbolsManifest
    {
        public const string FORMAT_ID = "hb-android-symbols";
        public const int FORMAT_VERSION = 1;

        [Serializable]
        public class Library
        {
            /// <summary> 예: arm64-v8a </summary>
            public string abi;
            /// <summary> 예: libil2cpp.so </summary>
            public string name;
            /// <summary> 산출물 안 so의 GNU BuildId (소문자 hex, 없으면 빈 문자열) </summary>
            public string buildId;
        }

        public string format = FORMAT_ID;
        public int formatVersion = FORMAT_VERSION;
        public string productName;
        public string version;
        public string versionCode;
        public string buildType;
        /// <summary> 커밋 짧은 해시 (-dirty · nogit 포함, BuildContext.SourceRevision) </summary>
        public string sourceRevision;
        /// <summary> Jenkins BUILD_NUMBER (Jenkins 빌드가 아니면 빈 문자열) </summary>
        public string jenkinsBuildNumber;
        public string unityVersion;
        /// <summary> 빌드 때의 Android 심볼 수준 (SymbolTable · Full) </summary>
        public string symbolLevel;
        /// <summary> 산출물 파일 이름 (.apk · .aab) </summary>
        public string artifact;
        /// <summary> 이 폴더 안 symbols.zip 파일 이름 </summary>
        public string symbolsZip;
        /// <summary> UTC ISO 8601 </summary>
        public string createdUtc;
        public List<Library> libraries = new List<Library>();
    }
}
