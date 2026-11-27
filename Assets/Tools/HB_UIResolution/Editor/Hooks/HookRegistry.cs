using System;
using System.Collections.Generic;
using UnityEditor;

namespace HB.UIResolution.Editor
{
    /// <summary>프로젝트의 <see cref="IUIResolutionHook"/> 구현을 찾는다 (추상 · 제네릭 정의 · 매개변수 있는 생성자만 있는 타입은 뺀다).</summary>
    internal static class HookRegistry
    {
        internal static List<Type> FindHookTypes()
        {
            var result = new List<Type>();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<IUIResolutionHook>())
            {
                if (type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
                    continue;
                if (type.GetConstructor(Type.EmptyTypes) == null)
                    continue;
                result.Add(type);
            }
            result.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            return result;
        }

        internal static IUIResolutionHook Create(string typeFullName)
        {
            foreach (Type type in FindHookTypes())
            {
                if (type.FullName == typeFullName)
                    return (IUIResolutionHook)Activator.CreateInstance(type);
            }
            throw new InvalidOperationException($"훅 타입을 찾지 못했다: {typeFullName}");
        }
    }
}
