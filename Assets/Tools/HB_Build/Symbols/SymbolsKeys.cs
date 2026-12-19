namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// Android 크래시 심볼 스텝이 쓰는 키 · 이름. 직접 짠 보관 스텝은 <see cref="FOLDER"/>로 모은 폴더를 읽는다.
    /// </summary>
    public static class SymbolsKeys
    {
        /// <summary> BuildContext.CustomData: 모으기 스텝이 만든 심볼 폴더 절대 경로 (심볼이 없으면 넣지 않음). 순서 110 뒤의 스텝에서 읽는다 </summary>
        public const string FOLDER = "HB.Symbols.Folder";

        /// <summary> 프로필 CustomEntries: 심볼 폴더를 복사할 상위 경로 (공유 폴더 · Google Drive for desktop 폴더 등). 비우면 복사 스텝이 꺼진다 </summary>
        public const string COPY_TO = "HB.Symbols.CopyTo";

        /// <summary> 프로필 CustomEntries: 업로드할 Google Drive 폴더 ID (공유 드라이브 안). 비우면 업로드 스텝이 꺼진다 </summary>
        public const string GDRIVE_FOLDER_ID = "HB.Symbols.GDriveFolderId";

        /// <summary> 서비스 계정 JSON 키 파일 경로를 담는 환경 변수 (키 · 경로는 git에 올라가는 프로필에 넣지 않는다) </summary>
        public const string GDRIVE_KEY_ENV = "HB_GDRIVE_SA_KEY";

        /// <summary> 심볼 폴더 안 목록 파일. 업로드는 이 파일을 마지막에 올리므로, 이 파일이 있으면 다 올라간 보관본이다 </summary>
        public const string MANIFEST_FILE = "manifest.json";

        /// <summary> 산출물 폴더 아래 심볼 폴더 이름 (BuildOutput/Android/Symbols/&lt;산출물 이름&gt;/) </summary>
        public const string SYMBOLS_DIR = "Symbols";
    }
}
