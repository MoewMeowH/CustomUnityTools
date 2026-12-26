using System;
using System.Collections.Generic;
using System.Globalization;

namespace HB.UIResolution.Flow
{
    internal enum FlowCommand
    {
        Wait,
        Gone,
        Tap,
        Scroll,
        Text,
        Shot,
    }

    internal sealed class FlowStep
    {
        /// <summary>파일의 줄 번호 (1부터).</summary>
        public int Line;
        public string Source;
        public FlowCommand Command;
        /// <summary>Shot이면 null.</summary>
        public FlowPath Path;
        /// <summary>Text는 기대하는 글자 (줄바꿈은 파일에 적은 <c>\n</c> 두 글자 그대로), Shot은 봐줄 것 (없으면 빈 글).</summary>
        public string Value = string.Empty;
        public string ShotName;
    }

    /// <summary>잘못된 줄 하나.</summary>
    internal sealed class FlowError
    {
        /// <summary>파일의 줄 번호 (1부터). 파일 전체가 문제면 0.</summary>
        public int Line;
        public string Source;
        public string Message;

        public override string ToString() => Line == 0 ? Message : $"{Line}번째 줄 \"{Source}\": {Message}";
    }

    /// <summary>플로우 파일(<c>*.qaflow</c>) 한 장. 한 줄에 할 일 하나, <c>#</c>으로 시작하는 줄은 주석.</summary>
    internal sealed class FlowScript
    {
        private const float k_DefaultTimeout = 10f;

        internal float TimeoutSeconds { get; private set; } = k_DefaultTimeout;
        /// <summary>timeout을 적은 줄 번호. 없으면 0.</summary>
        internal int TimeoutLine { get; private set; }
        internal List<FlowStep> Steps { get; } = new List<FlowStep>();

        /// <summary>잘못된 줄은 멈추지 않고 모두 <paramref name="errors"/>에 모은다. 하나라도 있으면 돌리지 않는다.</summary>
        internal static FlowScript Parse(string text, List<FlowError> errors)
        {
            var script = new FlowScript();
            var shotNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = (text ?? string.Empty).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string error = script.ParseLine(line, i + 1, shotNames);
                if (error != null)
                    errors.Add(new FlowError { Line = i + 1, Source = line, Message = error });
            }
            if (errors.Count == 0 && script.Steps.Count == 0)
                errors.Add(new FlowError { Message = "할 일이 한 줄도 없다." });
            return script;
        }

        /// <summary>할 일 하나를 파일에 적는 한 줄로. <paramref name="target"/>은 경로 (Shot은 이름), <paramref name="value"/>는 Text의 글자 · Shot의 봐줄 것.</summary>
        internal static string Format(FlowCommand command, string target, string value = "")
        {
            string word = command.ToString().ToLowerInvariant();
            switch (command)
            {
                case FlowCommand.Shot:
                    return value.Length == 0 ? $"{word} {target}" : $"{word} {target} | {value}";
                case FlowCommand.Text:
                    // 앞뒤 빈칸과 글자에 원래 있는 큰따옴표가 읽을 때 떨어지지 않게 감싼다.
                    bool wrap = value != value.Trim() || Unquote(value) != value;
                    return $"{word} {QuotePath(target)} = {(wrap ? $"\"{value}\"" : value)}".TrimEnd();
                default:
                    return $"{word} {QuotePath(target)}".TrimEnd();
            }
        }

        private static string QuotePath(string path)
        {
            path = path.Trim();
            if (path.Length > 0 && path[0] == '"')
                return path;
            foreach (char c in path)
            {
                if (char.IsWhiteSpace(c))
                    return "\"" + path + "\"";
            }
            return path;
        }

        private string ParseLine(string line, int number, HashSet<string> shotNames)
        {
            SplitWord(line, out string word, out string rest);
            var step = new FlowStep { Line = number, Source = line };
            switch (word)
            {
                case "timeout":
                    if (Steps.Count > 0)
                        return "timeout은 맨 위에 적는다.";
                    if (!float.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) || !(seconds > 0f) || float.IsInfinity(seconds))
                        return "timeout 뒤에는 0보다 큰 초를 적는다.";
                    TimeoutSeconds = seconds;
                    TimeoutLine = number;
                    return null;
                case "wait":
                    step.Command = FlowCommand.Wait;
                    break;
                case "gone":
                    step.Command = FlowCommand.Gone;
                    break;
                case "tap":
                    step.Command = FlowCommand.Tap;
                    break;
                case "scroll":
                    step.Command = FlowCommand.Scroll;
                    break;
                case "text":
                    step.Command = FlowCommand.Text;
                    break;
                case "shot":
                    step.Command = FlowCommand.Shot;
                    return AddShot(step, rest, shotNames);
                default:
                    return $"모르는 말 \"{word}\" (wait · gone · tap · scroll · text · shot · timeout)";
            }

            string error = ReadPath(rest, out step.Path, out string tail);
            if (error != null)
                return error;
            if (step.Command == FlowCommand.Text)
            {
                if (tail.Length == 0 || tail[0] != '=')
                    return "text 경로 = 값 (= 앞뒤에 빈칸)";
                step.Value = Unquote(tail.Substring(1).Trim());
            }
            else if (tail.Length > 0)
            {
                return "경로 뒤에 남는 글이 있다. 이름 · 글자에 빈칸이 있으면 경로 전체를 큰따옴표로 감싼다.";
            }
            Steps.Add(step);
            return null;
        }

        private string AddShot(FlowStep step, string rest, HashSet<string> shotNames)
        {
            int bar = rest.IndexOf('|');
            string name = (bar < 0 ? rest : rest.Substring(0, bar)).Trim();
            if (name.Length == 0)
                return "shot 뒤에 이름을 적는다.";
            foreach (char c in name)
            {
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                    return "shot 이름은 파일 이름이 되므로 글자 · 숫자 · _ · - 만 쓴다. 봐줄 것은 | 뒤에 적는다.";
            }
            if (!shotNames.Add(name))
                return $"shot 이름 \"{name}\"을 두 번 썼다.";
            step.ShotName = name;
            step.Value = bar < 0 ? string.Empty : rest.Substring(bar + 1).Trim();
            Steps.Add(step);
            return null;
        }

        private static string ReadPath(string rest, out FlowPath path, out string tail)
        {
            path = null;
            tail = string.Empty;
            if (rest.Length == 0)
                return "경로가 없다.";
            string text;
            if (rest[0] == '"')
            {
                int close = rest.IndexOf('"', 1);
                if (close < 0)
                    return "큰따옴표가 닫히지 않았다.";
                text = rest.Substring(1, close - 1);
                tail = rest.Substring(close + 1).Trim();
            }
            else
            {
                SplitWord(rest, out text, out tail);
            }
            path = FlowPath.Parse(text);
            return path == null ? "경로에 빈 이름이 있다." : null;
        }

        private static void SplitWord(string text, out string word, out string rest)
        {
            int end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
                end++;
            word = text.Substring(0, end);
            rest = text.Substring(end).Trim();
        }

        private static string Unquote(string text) =>
            text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"' ? text.Substring(1, text.Length - 2) : text;
    }
}
