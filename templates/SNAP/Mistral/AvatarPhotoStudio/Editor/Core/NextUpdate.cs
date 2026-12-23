using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 描画(OnGUI)の外で、次のエディタの更新のときに 1 回だけ実行する。
    /// GUI テストで EditorApplication.delayCall が 300 フレーム以上呼ばれないことがあった(原因は分かっていない)。
    /// そのときも EditorApplication.update は呼ばれていたので、こちらを使う
    /// </summary>
    public static class NextUpdate
    {
        static readonly List<Action> Queue = new List<Action>();

        public static void Run(Action action)
        {
            if (action == null) return;
            if (Queue.Count == 0) EditorApplication.update += Tick;
            Queue.Add(action);
        }

        static void Tick()
        {
            EditorApplication.update -= Tick;
            var actions = Queue.ToArray();
            Queue.Clear();
            foreach (var a in actions)
            {
                try { a(); }
                catch (ExitGUIException) { }
                catch (Exception e) { Debug.LogException(e); }
            }
        }
    }
}
