using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// プレビューの右の列:上に 12 個の設定タブ(4 列 × 3 段:
    ///   1 段目: 雰囲気 / ポーズ / 揺れ / 背景
    ///   2 段目: ライト / 影 / 効果 / 演出
    ///   3 段目: カメラ / ステッカー / 動画 / 書き出し
    /// 「ポーズ」のみ複数人向けの「配置」サブ切替を持ち、ほか 11 タブは 1 クリックで直接開く。
    /// いちばん下に撮影ボタンを置く。中身は編集中の内容で切り替える:
    ///   ふだん          … 設定のタブ
    ///   ポーズ調整中    … タブの代わりに、選んでいる関節に合わせた操作
    ///                     (手・指 → その手の形と指 / 腕・脚 → その関節を戻す・反対側へ写す / 体 → その関節を戻す)
    /// ウィンドウの下には操作を置かない(下は手が届きにくく操作しづらいため)。
    /// たたんだときは、ポーズ調整・手の形と撮影ボタンを左のポーズ一覧の下に出す
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const float SidePanelWidth = 290f;
        const float SideStripWidth = 18f;      // たたんだときの、開き直すための細い帯
        const float SideLabelWidth = 104f;     // 右の列の項目名の幅(既定だと入力欄が細くなりすぎる)
        const int SideTabColumns = 4;          // タブのボタンを 1 段に何個並べるか(12 個 → 3 段)

        struct TabGroup
        {
            public GUIContent Label;
            public SettingsTab[] Tabs;
            public GUIContent[] SubLabels;
        }

        // 右の列の 12 タブ(4 列 × 3 段)。視認性を優先し 11 項目を 1 クリック直達にし、複数人配置のみ「ポーズ」のサブ切替にまとめる
        static readonly TabGroup[] SideTabGroups =
        {
            // 1 段目: ベース・人物・背景
            new TabGroup
            {
                Label = new GUIContent("雰囲気", "雰囲気スタジオ\nライト・影・効果・背景・演出を 1 クリックでまとめて切り替え"),
                Tabs = new[] { SettingsTab.Mood },
            },
            new TabGroup
            {
                Label = new GUIContent("ポーズ", "ポーズの微調整・手の形・指の編集・左右反転・複数アバターの配置"),
                Tabs = new[] { SettingsTab.Pose, SettingsTab.Cast },
                SubLabels = new[]
                {
                    new GUIContent("ポーズ・手", "ポーズの微調整(関節・IK)・手の形・指の編集・左右反転"),
                    new GUIContent("配置", "複数アバターの並び・間隔・位置・向き"),
                },
            },
            new TabGroup
            {
                Label = new GUIContent("揺れ", "髪・スカートなど PhysBone の重力・風・めり込み防止・ちょい引っぱり"),
                Tabs = new[] { SettingsTab.Sway },
            },
            new TabGroup
            {
                Label = new GUIContent("背景", "単色・画像・Skybox・透過・グラデ・ワールド・スタジオ壁・背景色馴染み・鏡面/水鏡反射床"),
                Tabs = new[] { SettingsTab.Background },
            },
            // 2 段目: 光・影・絵作り
            new TabGroup
            {
                Label = new GUIContent("ライト", "シーンのライト / このツールのライト・光の模様(ゴボ)"),
                Tabs = new[] { SettingsTab.Light },
            },
            new TabGroup
            {
                Label = new GUIContent("影", "深い影・体の影・体の陰・環境遮蔽(AO)・床の影・接地影"),
                Tabs = new[] { SettingsTab.Shadow },
            },
            new TabGroup
            {
                Label = new GUIContent("効果", "被写界深度・色の調整・ブルーム・ブラックミスト・周辺減光・トーンカーブ・前景ボケ"),
                Tabs = new[] { SettingsTab.Effects },
            },
            new TabGroup
            {
                Label = new GUIContent("演出", "粒(キラキラ・花びら・雪など)・光の演出・霧/足元ミスト"),
                Tabs = new[] { SettingsTab.Fx },
            },
            // 3 段目: カメラ・出力系
            new TabGroup
            {
                Label = new GUIContent("カメラ", "画角(FOV)・数値調整・プレビュー画質・カメラプリセット"),
                Tabs = new[] { SettingsTab.Camera },
            },
            new TabGroup
            {
                Label = new GUIContent("ステッカー", "白フチステッカーの設定・1 クリック直接保存・仕上げ起動"),
                Tabs = new[] { SettingsTab.Sticker },
            },
            new TabGroup
            {
                Label = new GUIContent("動画", "ショート動画・ターンテーブルの作成と MP4 / GIF / 連番 PNG 書き出し"),
                Tabs = new[] { SettingsTab.Video },
            },
            new TabGroup
            {
                Label = new GUIContent("書き出し", "撮影サイズ・解像度・スーパーサンプリング・保存先フォルダ"),
                Tabs = new[] { SettingsTab.Export },
            },
        };

        static GUIContent[] _sideGroupLabels;
        static GUIContent[] SideGroupLabels => _sideGroupLabels ?? (_sideGroupLabels = SideTabGroups.Select(g => g.Label).ToArray());

        [SerializeField] int[] _sideSubIndex = new int[12];

        static int GroupIndexOf(SettingsTab tab)
        {
            for (int g = 0; g < SideTabGroups.Length; g++)
                if (System.Array.IndexOf(SideTabGroups[g].Tabs, tab) >= 0) return g;
            return 0;
        }

        [SerializeField] bool _sidePanelHidden;
        [SerializeField] Vector2 _sideScroll;
        Rect _previewArea;                     // 直近のプレビューの領域(テスト用)
        HumanBodyBones _sideSelected = HumanBodyBones.LastBone; // 右の列が合わせている関節(Layout のときだけ更新して、描画の途中で中身が変わらないようにする)
        bool _sideAdjusting;                                    // 同じく、ポーズ調整中の中身を出しているか

        /// <summary>右の列を出しているか(false なら細い帯だけで、仕上げと撮影は左の一覧の下)</summary>
        bool SidePanelShown => !_sidePanelHidden;

        /// <summary>プレビューの横幅に使える幅</summary>
        float PreviewColumnWidth => position.width - PosePanelWidth - (SidePanelShown ? SidePanelWidth : SideStripWidth);

        void DrawSidePanel()
        {
            if (Event.current.type == EventType.Layout)
            {
                _sideAdjusting = _adjustMode && _studio.Exists;
                _sideSelected = _handles.Selected;
            }

            if (_sidePanelHidden)
            {
                if (GUILayout.Button(new GUIContent("◀", "設定と撮影のパネルを開く"), GUILayout.Width(SideStripWidth), GUILayout.ExpandHeight(true)))
                    _sidePanelHidden = false;
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(SidePanelWidth), GUILayout.ExpandHeight(true)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (_sideAdjusting)
                    {
                        // ポーズ調整中は、タブの代わりに今の作業の名前を出す(終わると元のタブに戻る)
                        GUILayout.Label("ポーズ調整中", EditorStyles.boldLabel);
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(new GUIContent("終了", "ポーズ調整を終わって、設定のタブに戻る(Esc でも)"), EditorStyles.miniButton, GUILayout.Width(44f)))
                            SetAdjustMode(false);
                    }
                    else
                    {
                        if (_sideSubIndex == null || _sideSubIndex.Length != SideTabGroups.Length)
                            _sideSubIndex = new int[SideTabGroups.Length];
                        int curGroup = GroupIndexOf(_tab);
                        int curSub = System.Array.IndexOf(SideTabGroups[curGroup].Tabs, _tab);
                        if (curSub >= 0) _sideSubIndex[curGroup] = curSub;

                        int pickedGroup = GUILayout.SelectionGrid(curGroup, SideGroupLabels, SideTabColumns, EditorStyles.miniButton);
                        if (pickedGroup != curGroup)
                        {
                            var grp = SideTabGroups[pickedGroup];
                            int sub = Mathf.Clamp(_sideSubIndex[pickedGroup], 0, grp.Tabs.Length - 1);
                            _tab = grp.Tabs[sub];
                        }
                    }
                    if (GUILayout.Button(new GUIContent("▶", "このパネルをたたんでプレビューを広くする\n(ポーズ調整・手の形と撮影ボタンは左の一覧の下に移る)"),
                            EditorStyles.miniButton, GUILayout.Width(20f)))
                        _sidePanelHidden = true;
                }
                if (!_sideAdjusting)
                {
                    int curGroup = GroupIndexOf(_tab);
                    var grp = SideTabGroups[curGroup];
                    if (grp.Tabs.Length > 1 && grp.SubLabels != null)
                    {
                        int curSub = Mathf.Max(0, System.Array.IndexOf(grp.Tabs, _tab));
                        int pickedSub = GUILayout.Toolbar(curSub, grp.SubLabels, EditorStyles.miniButton);
                        if (pickedSub != curSub)
                        {
                            _sideSubIndex[curGroup] = pickedSub;
                            _tab = grp.Tabs[pickedSub];
                        }
                    }
                }
                GUILayout.Space(2f);

                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = SideLabelWidth;
                _sideScroll = EditorGUILayout.BeginScrollView(_sideScroll, GUILayout.ExpandHeight(true));
                if (_sideAdjusting) DrawAdjustContext();
                else DrawSettingsTab(true);
                EditorGUILayout.EndScrollView();
                EditorGUIUtility.labelWidth = labelWidth;

                if (!_sideAdjusting)
                {
                    if (_tab == SettingsTab.Mood) DrawMoodStickyFooter();
                    else if (_tab == SettingsTab.Fx) DrawFxStickyFooter();
                }

                DrawCaptureControls();
            }
            if (Event.current.type == EventType.Repaint) _sidePanelRect = GUILayoutUtility.GetLastRect();
        }

        Rect _sidePanelRect; // 直近の右の列の領域(動画のプレビュー中に、ほかの所を触ったかを調べる)

        /// <summary>選んでいるタブの中身。side = 右の列(ポーズの仕上げは 1 段に 1 つずつ並べる)</summary>
        void DrawSettingsTab(bool side)
        {
            switch (_tab)
            {
                case SettingsTab.Pose:
                    SideHeader("ポーズ調整");
                    DrawAdjustControls(side);
                    GUILayout.Space(6f);
                    SideHeader("手の形");
                    DrawHandAndMirrorControls(side);
                    break;
                case SettingsTab.Cast: DrawCastTab(); break;
                case SettingsTab.Camera: DrawCameraTab(); break;
                case SettingsTab.Light: DrawLightTab(); break;
                case SettingsTab.Shadow: DrawShadowTab(); break;
                case SettingsTab.Background: DrawBackgroundTab(); break;
                case SettingsTab.Effects: DrawEffectsTab(); break;
                case SettingsTab.Sway: DrawSwayTab(); break;
                case SettingsTab.Mood: DrawMoodTab(); break;
                case SettingsTab.Fx: DrawFxTab(); break;
                case SettingsTab.Video: DrawVideoTab(); break;
                case SettingsTab.Export: DrawExportTab(); break;
                case SettingsTab.Sticker: DrawStickerSideTab(); break;
            }
        }

        // ---- ポーズ調整中の中身(選んでいる関節に合わせる) -------------------------

        enum Limb { None, Arm, Leg }

        /// <summary>関節がどの腕・脚か。left は左側なら true</summary>
        static Limb LimbOf(HumanBodyBones b, out bool left)
        {
            string n = b.ToString();
            left = n.StartsWith("Left", System.StringComparison.Ordinal);
            if (!left && !n.StartsWith("Right", System.StringComparison.Ordinal)) return Limb.None;
            if (n.Contains("Leg") || n.Contains("Foot") || n.Contains("Toes")) return Limb.Leg;
            if (n.Contains("Shoulder") || n.Contains("Arm") || n.Contains("Hand") || PoseHandles.IsFinger(b)) return Limb.Arm;
            return Limb.None; // 目など
        }

        void DrawAdjustContext()
        {
            var bone = _sideSelected;
            bool selected = bone != HumanBodyBones.LastBone;
            var hand = selected ? PoseHandles.HandSideOf(bone) : null;

            SideHeader(selected ? "選んでいる関節: " + PoseHandles.LabelOf(bone) : "関節を選んでください");
            if (!selected)
            {
                EditorGUILayout.LabelField("プレビューの関節の印をクリックすると、その関節に合わせた操作がここに出ます。", EditorStyles.wordWrappedMiniLabel);
                GUILayout.Space(4f);
                EditorGUILayout.LabelField(AdjustHint, EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                bool moved = _boneOffsets.Any(o => o.Bone == bone);
                using (new EditorGUI.DisabledScope(!moved))
                {
                    if (GUILayout.Button(new GUIContent("この関節を戻す", "選んでいる関節だけ、ポーズの元の向きに戻す(Undo 可)")))
                    {
                        Undo.RecordObject(this, PoseHandles.LabelOf(bone) + "を戻す");
                        _boneOffsets.RemoveAll(o => o.Bone == bone);
                        _pose.SetBoneOffsets(OffsetPairs);
                    }
                }

                var limb = LimbOf(bone, out bool left);
                if (hand != null) DrawHandContext(hand.Value);
                else if (limb != Limb.None) DrawLimbContext(limb, left);
            }

            GUILayout.Space(8f);
            SideHeader("ポーズ全体");
            DrawAdjustToggles(true);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent(_mirror ? "左右反転(反転中)" : "左右反転",
                        "今のポーズ(調整・手の形を含む)を左右反転\nもう一度押すと戻る"), EditorStyles.miniButtonLeft))
                    FlipPose();
                using (new EditorGUI.DisabledScope(_boneOffsets.Count == 0 && !_mirror))
                {
                    if (GUILayout.Button(new GUIContent("全部リセット", "動かした関節・左右反転を全部戻す(Undo 可)"), EditorStyles.miniButtonRight))
                        ClearAdjustments(true);
                }
            }
            if (GUILayout.Button(new GUIContent("ポーズを保存…", "今のポーズ(調整を含む)を .anim で保存して一覧に追加")))
                NextUpdate.Run(SaveAdjustedPose);
        }

        /// <summary>手・指を選んでいるとき:その手の形と、指の曲げ・開き</summary>
        void DrawHandContext(bool left)
        {
            GUILayout.Space(6f);
            SideHeader(left ? "左手" : "右手");
            if (GUILayout.Button(new GUIContent("手に寄る", "この手のアップにする(指の関節を動かしやすく)")))
                FocusSelectedHand();

            EditorGUI.BeginChangeCheck();
            int shape = EditorGUILayout.Popup(new GUIContent("手の形", "ポーズのまま:ポーズの指をそのまま使う"),
                left ? _leftHand : _rightHand, HandShapes.Labels);
            if (EditorGUI.EndChangeCheck()) SetHandShapes(left ? shape : _leftHand, left ? _rightHand : shape);

            _fingerEditorSide = left ? 0 : 1; // 指の編集も、選んでいる手に合わせる
            DrawFingerEditor(true);
        }

        /// <summary>腕・脚の関節を選んでいるとき:その腕・脚を反対側へ写す</summary>
        void DrawLimbContext(Limb limb, bool left)
        {
            bool arm = limb == Limb.Arm;
            string part = arm ? "腕" : "脚";
            string from = left ? "左" : "右", to = left ? "右" : "左";
            GUILayout.Space(6f);
            SideHeader(from + part);
            if (GUILayout.Button(new GUIContent($"この{part}の形を{to}{part}へ写す", $"{from}{part}の形を{to}{part}へ写して左右対称にする(Undo 可)")))
                CopyLimb(arm, left);
            if (GUILayout.Button(new GUIContent($"{to}{part}の形をこの{part}へ写す", $"{to}{part}の形を{from}{part}へ写す(Undo 可)")))
                CopyLimb(arm, !left);
        }

        static void SideHeader(string text)
        {
            GUILayout.Label(text, EditorStyles.miniBoldLabel);
        }

        /// <summary>プリセットのボタンを、細い列でも収まるよう 3 個ずつ折り返して並べる。押されたものの番号(なければ -1)</summary>
        static int PresetButtons(string[] names)
        {
            const int perRow = 3;
            GUILayout.Label("プリセット", EditorStyles.miniLabel);
            int clicked = -1;
            for (int start = 0; start < names.Length; start += perRow)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = start; i < start + perRow; i++)
                    {
                        if (i < names.Length)
                        {
                            if (GUILayout.Button(names[i], EditorStyles.miniButton, GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true))) clicked = i;
                        }
                        else GUILayout.Label("", GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true)); // 最後の段もボタンの幅をそろえる
                    }
                }
            }
            return clicked;
        }
    }
}
