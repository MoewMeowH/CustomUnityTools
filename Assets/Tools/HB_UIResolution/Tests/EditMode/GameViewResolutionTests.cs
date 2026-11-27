using HB.UIResolution.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Tests
{
    public sealed class GameViewResolutionTests
    {
        /// <summary>Unity 버전이 바뀌어 Game 뷰 internal 멤버가 없어지면 여기서 실패한다.</summary>
        [Test]
        public void ReflectionTargets_AllFound()
        {
            var missing = GameViewResolution.FindMissingMembers();
            Assert.That(missing, Is.Empty, "못 찾은 멤버: " + string.Join(", ", missing));
        }

        [Test, Explicit("사용자 전역 Game 뷰 사이즈 파일(모든 프로젝트 공유)을 잠깐 바꿨다 되돌린다. Game 뷰가 있는 에디터에서만.")]
        public void SetThenEnd_RestoresSelectionAndRemovesSlot()
        {
            Vector2 before = Handles.GetMainGameViewSize();

            GameViewResolution.Begin();
            try
            {
                GameViewResolution.Set(1080, 2340);
                Assert.That(Handles.GetMainGameViewSize(), Is.EqualTo(new Vector2(1080, 2340)));
                Assert.That(GameViewResolution.SlotCount(), Is.EqualTo(1));

                GameViewResolution.Set(2340, 1080);
                Assert.That(Handles.GetMainGameViewSize(), Is.EqualTo(new Vector2(2340, 1080)));
                Assert.That(GameViewResolution.SlotCount(), Is.EqualTo(1), "같은 이름 슬롯을 재사용해야 한다");
            }
            finally
            {
                GameViewResolution.End();
            }

            Assert.That(GameViewResolution.IsActive, Is.False);
            Assert.That(GameViewResolution.SlotCount(), Is.EqualTo(0));
            Assert.That(Handles.GetMainGameViewSize(), Is.EqualTo(before));
        }
    }
}
