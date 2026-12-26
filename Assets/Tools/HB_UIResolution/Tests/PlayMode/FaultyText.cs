using System;
using UnityEngine.UI;

namespace HB.UIResolution.Tests
{
    /// <summary>글자를 읽을 때 예외를 던지는, 게임이 잘못 만든 글자 요소.</summary>
    internal sealed class FaultyText : Text
    {
        public static bool IsFaulty;

        public override string text
        {
            get => IsFaulty ? throw new InvalidOperationException("시험용 예외") : base.text;
            set => base.text = value;
        }
    }
}
