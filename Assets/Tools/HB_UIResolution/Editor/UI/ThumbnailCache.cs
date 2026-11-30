using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 뷰어 그림 캐시. 파일 읽기는 작업 스레드(공유 폴더가 느릴 수 있다), PNG 풀기 · 줄이기는 메인 스레드에서 한 번에 몇 장씩.
    /// 축소본은 개수 상한까지만 두고 오래 안 쓴 것부터 버린다. 큰 그림은 한 장만 둔다.
    /// </summary>
    internal sealed class ThumbnailCache : IDisposable
    {
        internal enum State { Loading, Ready, Missing }

        private sealed class Slot
        {
            public State State;
            public Texture2D Texture;
            public long LastUse;
            public int UsedAtMs;
            public string Error;
        }

        private readonly int m_MaxSide;
        private readonly int m_Capacity;
        private readonly Dictionary<string, Slot> m_Slots = new Dictionary<string, Slot>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> m_Requests = new Queue<string>();
        private readonly ConcurrentQueue<(int gen, string path, byte[] bytes, string error)> m_Loaded = new ConcurrentQueue<(int, string, byte[], string)>();
        private int m_InFlight;
        private int m_Generation;
        private long m_Clock;
        private const int k_MaxInFlight = 2;
        private const int k_DecodePerTick = 3;
        private const int k_RecentMs = 2000;

        internal ThumbnailCache(int maxSide, int capacity)
        {
            m_MaxSide = maxSide;
            m_Capacity = capacity;
        }

        /// <summary>그림을 달라고 한다 — 있으면 돌려주고, 없으면 읽기를 걸고 null.</summary>
        internal Texture2D Get(string path, out State state)
        {
            state = State.Missing;
            if (string.IsNullOrEmpty(path))
                return null;
            if (m_Slots.TryGetValue(path, out Slot slot))
            {
                slot.LastUse = ++m_Clock;
                slot.UsedAtMs = Environment.TickCount;
                state = slot.State;
                return slot.Texture;
            }
            m_Slots.Add(path, new Slot { State = State.Loading, LastUse = ++m_Clock, UsedAtMs = Environment.TickCount });
            m_Requests.Enqueue(path);
            state = State.Loading;
            return null;
        }

        internal string ErrorOf(string path) => path != null && m_Slots.TryGetValue(path, out Slot s) ? s.Error : null;

        /// <summary>에디터 업데이트마다 부른다. 새로 준비된 그림이 있으면 true (다시 그리기).</summary>
        internal bool Tick()
        {
            while (m_InFlight < k_MaxInFlight && m_Requests.Count > 0)
            {
                string path = m_Requests.Dequeue();
                if (!m_Slots.TryGetValue(path, out Slot slot) || slot.State != State.Loading)
                    continue;
                int gen = m_Generation;
                Interlocked.Increment(ref m_InFlight);
                Task.Run(() =>
                {
                    try
                    {
                        m_Loaded.Enqueue((gen, path, File.ReadAllBytes(path), null));
                    }
                    catch (Exception e)
                    {
                        m_Loaded.Enqueue((gen, path, null, e.Message));
                    }
                    finally
                    {
                        Interlocked.Decrement(ref m_InFlight);
                    }
                });
            }

            bool changed = false;
            for (int i = 0; i < k_DecodePerTick && m_Loaded.TryDequeue(out var done); i++)
            {
                if (done.gen != m_Generation || !m_Slots.TryGetValue(done.path, out Slot slot) || slot.State != State.Loading)
                    continue;
                changed = true;
                if (done.bytes == null)
                {
                    slot.State = State.Missing;
                    slot.Error = done.error;
                    continue;
                }
                Texture2D tex = Decode(done.bytes, m_MaxSide, out string error);
                slot.State = tex != null ? State.Ready : State.Missing;
                slot.Texture = tex;
                slot.Error = error;
            }
            if (changed)
                Evict();
            return changed;
        }

        private void Evict()
        {
            if (m_Slots.Count <= m_Capacity)
                return;
            // 방금(2초 안) 그린 칸은 버리지 않는다 — 보이는 칸이 상한보다 많으면 상한을 잠시 넘긴다 (버리고 다시 읽기가 되풀이되지 않게).
            int now = Environment.TickCount;
            var ready = new List<KeyValuePair<string, Slot>>();
            foreach (KeyValuePair<string, Slot> kv in m_Slots)
            {
                if (kv.Value.State != State.Loading && unchecked(now - kv.Value.UsedAtMs) > k_RecentMs)
                    ready.Add(kv);
            }
            ready.Sort((a, b) => a.Value.LastUse.CompareTo(b.Value.LastUse));
            for (int i = 0; i < ready.Count && m_Slots.Count > m_Capacity; i++)
            {
                if (ready[i].Value.Texture != null)
                    Object.DestroyImmediate(ready[i].Value.Texture);
                m_Slots.Remove(ready[i].Key);
            }
        }

        /// <summary>PNG를 풀어 긴 변이 maxSide 이하가 되게 줄인다 (0이면 원본 크기). 실패면 null.</summary>
        internal static Texture2D Decode(byte[] png, int maxSide, out string error)
        {
            error = null;
            var full = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            if (!full.LoadImage(png, false))
            {
                Object.DestroyImmediate(full);
                error = "PNG를 풀지 못했다";
                return null;
            }
            int w = full.width, h = full.height;
            if (maxSide <= 0 || Mathf.Max(w, h) <= maxSide)
            {
                full.Apply(false, true);
                return full;
            }
            float scale = (float)maxSide / Mathf.Max(w, h);
            int tw = Mathf.Max(1, Mathf.RoundToInt(w * scale)), th = Mathf.Max(1, Mathf.RoundToInt(h * scale));
            RenderTexture rt = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture prev = RenderTexture.active;
            try
            {
                Graphics.Blit(full, rt);
                RenderTexture.active = rt;
                var small = new Texture2D(tw, th, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                small.ReadPixels(new Rect(0, 0, tw, th), 0, 0, false);
                small.Apply(false, true);
                return small;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(full);
            }
        }

        internal void Clear()
        {
            m_Generation++;
            foreach (Slot slot in m_Slots.Values)
            {
                if (slot.Texture != null)
                    Object.DestroyImmediate(slot.Texture);
            }
            m_Slots.Clear();
            m_Requests.Clear();
            while (m_Loaded.TryDequeue(out _)) { }
        }

        public void Dispose() => Clear();
    }
}
