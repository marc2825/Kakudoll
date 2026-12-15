using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    // 一時的な補助ウィンドウ。文書・プロンプト・モデルの応答をシリアライズしない。
    internal sealed class VlatAutoAdjustWindow : EditorWindow
    {
        private static readonly string[] Modes = { "プリセット", "輪郭", "文章" };
        private static readonly string[] ContourModes = { "目標の PNG", "左を基準に右を合わせる", "右を基準に左を合わせる" };
        private static readonly string[] Presets = { "幅を狭く", "幅を広く", "下側を細く", "縦を短く", "縦を長く", "少し左へ", "少し右へ", "少し上へ", "少し下へ" };
        private static readonly VlatAdjustmentIntent[] Adjustments =
        {
            new VlatAdjustmentIntent(-8, 0, 0, 0, 0), new VlatAdjustmentIntent(8, 0, 0, 0, 0),
            new VlatAdjustmentIntent(0, 0, -10, 0, 0), new VlatAdjustmentIntent(0, -8, 0, 0, 0),
            new VlatAdjustmentIntent(0, 8, 0, 0, 0), new VlatAdjustmentIntent(0, 0, 0, -4, 0),
            new VlatAdjustmentIntent(0, 0, 0, 4, 0), new VlatAdjustmentIntent(0, 0, 0, 0, 4),
            new VlatAdjustmentIntent(0, 0, 0, 0, -4)
        };

        [NonSerialized] private VlatAutoAdjustment _edit;
        [NonSerialized] private Action _refresh;
        [NonSerialized] private Action _manual;
        [NonSerialized] private Texture2D _mask;
        [NonSerialized] private Texture2D _referenceImage;
        [NonSerialized] private bool _flatBackground;
        [NonSerialized] private RenderTexture _render;
        [NonSerialized] private VlatContour _reference;
        [NonSerialized] private VlatAdjustmentIntent? _parsed;
        [NonSerialized] private bool _useModel;
        [NonSerialized] private Task<VlatAdjustmentIntent> _pending;
        [NonSerialized] private CancellationTokenSource _cancel;
        [NonSerialized] private string _model = "qwen3:0.6b", _instruction = "";
        [NonSerialized] private string _error, _info;
        [NonSerialized] private int _mode, _preset, _contourMode;
        [NonSerialized] private float _strength = 100;
        [NonSerialized] private Vector2 _scroll;

        internal static VlatAutoAdjustWindow Open(VlatPreviewController preview, Action refresh, Action manual)
        {
            var window = CreateInstance<VlatAutoAdjustWindow>();
            try
            {
                window.titleContent = new GUIContent("Kakudoll 自動調整");
                window.minSize = new Vector2(390, 500);
                window._edit = preview.BeginAutoAdjustment();
                window._refresh = refresh;
                window._manual = manual;
                var camera = preview.GetCamera(VlatPreviewView.Main);
                window._render = new RenderTexture(camera.pixelWidth, camera.pixelHeight, 24)
                    { hideFlags = HideFlags.HideAndDontSave };
                window.ShowUtility();
                return window;
            }
            catch { DestroyImmediate(window); throw; }
        }

        private void OnGUI()
        {
            if (_edit == null) return;
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("選んだキーと頂点を自動調整", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("選択範囲となじませる範囲に、今の形からの差分を加えます。適用するまで文書は変わりません。", MessageType.Info);
            using (new EditorGUI.DisabledScope(_pending != null))
            {
                EditorGUI.BeginChangeCheck();
                _mode = GUILayout.Toolbar(_mode, Modes);
                _strength = EditorGUILayout.Slider("強さ（%）", _strength, 1, 100);
                if (EditorGUI.EndChangeCheck()) ResetCandidate();
                if (_mode == 0)
                {
                    EditorGUI.BeginChangeCheck();
                    _preset = EditorGUILayout.Popup("調整", _preset, Presets);
                    if (EditorGUI.EndChangeCheck()) ResetCandidate();
                }
                else if (_mode == 1) DrawContour();
                else DrawLanguage();

                if (_mode != 2 || _parsed.HasValue)
                    using (new EditorGUI.DisabledScope(_mode == 1 && _contourMode == 0 && _reference == null))
                        if (GUILayout.Button(_mode == 2 ? "この数値で再計算" : "候補を作る")) Run(Propose);
            }

            if (_pending != null && GUILayout.Button("生成中…　中止する")) Cancel();
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Warning);
            if (!string.IsNullOrEmpty(_info)) EditorGUILayout.HelpBox(_info, MessageType.Info);
            if (_edit.CanApply)
            {
                EditorGUILayout.LabelField($"候補　{_edit.Changed:N0} 頂点　適用する強さ {_edit.Strength:P1}", EditorStyles.boldLabel);
                if (_edit.Target != null)
                {
                    EditorGUILayout.LabelField($"輪郭の一致度（IoU）　{_edit.Before:P2} → {_edit.After:P2}");
                    EditorGUILayout.LabelField("橙ははみ出し、水色は不足、白は一致");
                }
                var rect = GUILayoutUtility.GetRect(1, Mathf.Clamp(position.height - 365, 150, 480), GUILayout.ExpandWidth(true));
                if (_mask != null)
                {
                    rect.width *= .5f;
                    GUI.DrawTexture(new Rect(rect.xMax, rect.y, rect.width, rect.height), _mask, ScaleMode.ScaleToFit);
                }
                GUI.DrawTexture(rect, _render, ScaleMode.ScaleToFit, false);
            }
            EditorGUILayout.EndScrollView();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("閉じて手動に戻る")) { _manual(); GUIUtility.ExitGUI(); }
                using (new EditorGUI.DisabledScope(!_edit.CanApply || _pending != null))
                    if (GUILayout.Button("この候補を適用"))
                    {
                        Run(_edit.Apply);
                        if (string.IsNullOrEmpty(_error))
                        {
                            _refresh();
                            Close();
                            GUIUtility.ExitGUI();
                        }
                    }
            }
        }

        private void DrawContour()
        {
            EditorGUI.BeginChangeCheck();
            _contourMode = EditorGUILayout.Popup("目標", _contourMode, ContourModes);
            if (EditorGUI.EndChangeCheck()) ResetCandidate();
            if (_contourMode != 0)
            {
                EditorGUILayout.HelpBox("パーツの輪郭から中心を推定します。正面から見て直す側の頂点を選んでください。左右は画面上の向きです。", MessageType.Info);
                return;
            }
            EditorGUI.BeginChangeCheck();
            _flatBackground = EditorGUILayout.ToggleLeft("単色背景のカラー画像・閉じた線画から輪郭を抽出", _flatBackground);
            if (EditorGUI.EndChangeCheck()) ClearReference();
            EditorGUILayout.LabelField(_flatBackground
                ? "不透明な PNG の端から背景色を判定します。対象の外周を閉じ、四辺に同じ色の余白を残してください。"
                : "対象パーツだけの輪郭を、黒い背景に白、または透明な背景に不透明で描きます。", EditorStyles.wordWrappedLabel);
            if (GUILayout.Button("この視点のひな形を新規保存…"))
            {
                var path = EditorUtility.SaveFilePanel("新しい名前で保存", "", "Kakudoll-mask", "png");
                if (!string.IsNullOrEmpty(path)) Run(() =>
                {
                    VlatContourPng.Save(_edit.Source, path);
                    _info = "黒地に白のひな形を保存しました。構図を変えずに輪郭を描き直してください。";
                });
            }
            if (GUILayout.Button(_reference == null ? "目標の PNG を開く…" : "目標の PNG を読み直す…"))
            {
                var path = EditorUtility.OpenFilePanel("目標の輪郭を選ぶ", "", "png");
                if (!string.IsNullOrEmpty(path)) Run(() =>
                {
                    ClearReference();
                    var target = VlatContourPng.Load(path, _edit.Source.Width, _edit.Source.Height, _flatBackground);
                    _referenceImage = VlatContourPng.Texture(target);
                    _reference = target;
                });
            }
            if (_referenceImage != null && !_edit.CanApply)
            {
                EditorGUILayout.LabelField("読み込んだ輪郭（白が目標）");
                GUI.DrawTexture(GUILayoutUtility.GetRect(1, 112, GUILayout.ExpandWidth(true)), _referenceImage, ScaleMode.ScaleToFit);
            }
        }

        private void ClearReference()
        {
            ResetCandidate();
            _reference = null;
            if (_referenceImage != null) DestroyImmediate(_referenceImage);
        }

        private void DrawLanguage()
        {
            EditorGUI.BeginChangeCheck();
            _useModel = EditorGUILayout.ToggleLeft("ローカル LLM（Ollama）を使う", _useModel);
            if (_useModel)
            {
                EditorGUILayout.HelpBox("生成ボタンを押すとモデル名と文章、固定の指示だけをこの PC の Ollama（127.0.0.1:11434）へ送ります。ローカルモデルを用意し、個人情報は書かないでください。", MessageType.Info);
                _model = EditorGUILayout.TextField("モデル", _model);
            }
            else EditorGUILayout.LabelField("通信なし。幅・高さ・あごの幅・左右・上下を「、」で区切って指定します。", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("例　横幅を 5% 狭く、少し上へ");
            _instruction = GUILayout.TextArea(_instruction, 400, EditorStyles.textArea, GUILayout.MinHeight(42));
            if (EditorGUI.EndChangeCheck()) { _parsed = null; ResetCandidate(); }
            if (GUILayout.Button(_useModel ? "Ollama で調整量を生成" : "文章から候補を作る"))
            {
                ResetCandidate();
                _parsed = null;
                if (_useModel)
                {
                    _cancel = new CancellationTokenSource();
                    _pending = VlatOllamaAdjustment.Generate(_model, _instruction, _cancel.Token);
                }
                else if (VlatJapaneseAdjustment.TryParse(_instruction, out var intent))
                {
                    _parsed = intent;
                    Run(Propose);
                }
                else _error = "指示を読み取れません。例のように方向と量（1～15%）を指定してください。";
            }
            if (_parsed.HasValue) EditorGUILayout.LabelField(_parsed.Value.Description, EditorStyles.wordWrappedLabel);
        }

        private void Update()
        {
            if (_edit == null) { Close(); return; }
            if (_pending == null || !_pending.IsCompleted) return;
            var task = _pending;
            _pending = null;
            _cancel.Dispose();
            _cancel = null;
            Run(() => { _parsed = task.GetAwaiter().GetResult(); Propose(); });
            Repaint();
        }

        private void Propose()
        {
            ResetCandidate();
            if (_mode == 1) _edit.Fit(_contourMode == 0 ? _reference : _edit.Source.Mirror(_contourMode == 1), _strength / 100);
            else _edit.Propose(_mode == 0 ? Adjustments[_preset] : _parsed.Value, _strength / 100);
            if (_mode == 2 && _useModel && VlatJapaneseAdjustment.TryParse(_instruction, out var local) && !local.Equals(_parsed.Value))
                _info = "LLM と定型文の解釈が違います。方向と数値を確認してください。定型文では " + local.Description;
            _edit.Render(_render);
            if (_mode == 1) _mask = VlatContourPng.Texture(_edit.Candidate, _edit.Target);
        }

        private void ResetCandidate()
        {
            _error = _info = null;
            _edit.Invalidate();
            if (_mask != null) DestroyImmediate(_mask);
        }

        private void Run(Action action)
        {
            _error = _info = null;
            try { action(); }
            catch (Exception ex)
            {
                ResetCandidate();
                _error = ex is HttpRequestException || ex is OperationCanceledException
                    ? "Ollama に接続できないか、時間切れです。起動状態を確認してください。プリセットと PNG はそのまま使えます。"
                    : ex.Message;
            }
        }

        private void Cancel()
        {
            // 閉じた後に失敗した要求も観測する。応答や文章はログに残さない。
            _pending?.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _cancel?.Cancel();
            _cancel?.Dispose();
            _cancel = null;
            _pending = null;
        }

        private void OnDisable()
        {
            Cancel();
            _edit?.Dispose();
            _edit = null;
            if (_mask != null) DestroyImmediate(_mask);
            if (_referenceImage != null) DestroyImmediate(_referenceImage);
            if (_render != null) DestroyImmediate(_render);
        }
    }
}
