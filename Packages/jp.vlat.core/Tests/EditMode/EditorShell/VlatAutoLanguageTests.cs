using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using VLat.Editor.Authoring;

namespace VLat.Tests.Edit
{
    /// <summary>ローカル LLM の要求・応答と編集候補の境界をネットワークなしで確かめます。</summary>
    public sealed class VlatAutoLanguageTests
    {
        private const string Valid = "{\"変更\":[{\"操作\":\"横幅を狭める\",\"量\":5}]}";
        private const string Text = "横幅を5%狭く";

        /// <summary>基本操作は通信せず、全角の数字や複数の変更を含む指示を読めます。</summary>
        [TestCase("横幅を５％狭く、３％上に", -5, 0, 0, 0, 3)]
        [TestCase("高さを 2% 短く、少し右へ", 0, -2, 0, 3, 0)]
        [TestCase("あごだけ少し細くしたい", 0, 0, -3, 0, 0)]
        [TestCase("少しだけ縦に長く", 0, 3, 0, 0, 0)]
        [TestCase("少し左に寄せて", 0, 0, 0, -3, 0)]
        [TestCase("10％だけ上へ", 0, 0, 0, 0, 10)]
        [TestCase("ちょっと下げて", 0, 0, 0, 0, -3)]
        [TestCase("幅を広げてください", 6, 0, 0, 0, 0)]
        [TestCase("高さを4％上げて", 0, 4, 0, 0, 0)]
        [TestCase("全体を5％小さく、2％下に", -5, -5, 0, 0, -2)]
        [TestCase("選択範囲を少し大きく", 3, 3, 0, 0, 0)]
        [TestCase("左へ4％動かして", 0, 0, 0, -4, 0)]
        [TestCase("あごの幅を少し細くして", 0, 0, -3, 0, 0)]
        [TestCase("幅を2%縮めて、1%下に", -2, 0, 0, 0, -1)]
        [TestCase("４％ほどもっと細身にして", -4, 0, 0, 0, 0)]
        [TestCase("下半分の輪郭だけ５％広げて", 0, 0, 5, 0, 0)]
        [TestCase("あごのあたりを少しシャープに", 0, 0, -3, 0, 0)]
        [TestCase("位置を少し下げてくれる？", 0, 0, 0, 0, -3)]
        public void OfflineJapanese(string text, int width, int height, int lower, int right, int up)
        {
            Assert.That(VlatJapaneseAdjustment.TryParse(text, out var intent), Is.True);
            Assert.That(intent, Is.EqualTo(new VlatAdjustmentIntent(width, height, lower, right, up)));
        }

        /// <summary>否定、曖昧な方向、重複、範囲外、未対応命令を部分的に適用しません。</summary>
        [TestCase("幅を広くしない")]
        [TestCase("右へ、左へ")]
        [TestCase("16%下げて")]
        [TestCase("横幅を狭く、ファイルを保存")]
        [TestCase("300%上へ")]
        [TestCase("無変更")]
        [TestCase("あごを短く")]
        [TestCase("顎を長くして")]
        [TestCase("全体を小さく、幅を広く")]
        [TestCase("高さを下げて、全体を大きく")]
        [TestCase("位置を広げて")]
        public void OfflineRejectsUnknown(string text) => Assert.That(VlatJapaneseAdjustment.TryParse(text, out _), Is.False);

        /// <summary>方向が食い違うモデルの返答は、解釈を選ぶまで直前の候補ごと適用を禁止します。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void ConflictRequiresAnExplicitChoice(bool useTemplate)
        {
            using var f = new VlatKeyformPreviewFixture(true);
            VlatKeyformDragTests.Prepare(f, true);
            var before = f.Session.ContentFingerprint;
            var window = VlatAutoAdjustWindow.Open(f.Preview, () => { }, () => { });
            try
            {
                var generated = new VlatAdjustmentIntent(4, 0, 0, 0, 0);
                window.UseIntent(generated, "幅を4%広く");
                Assert.That(window.CanApply, Is.True);
                window.UseIntent(generated, "左へ4％動かして");
                Assert.That(window.NeedsChoice, Is.True);
                Assert.That(window.CanApply, Is.False);
                window.ChooseIntent(useTemplate);
                Assert.That(window.NeedsChoice, Is.False);
                Assert.That(window.CanApply, Is.True);
                Assert.That(f.Session.ContentFingerprint, Is.EqualTo(before));
            }
            finally { window.Close(); }
        }

        private sealed class LocalHandler : HttpMessageHandler
        {
            internal string Response;
            internal HttpStatusCode Status = HttpStatusCode.OK;
            internal string Body;
            internal Uri Uri;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Uri = request.RequestUri;
                Body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                return new HttpResponseMessage(Status) { Content = new StringContent(Response) };
            }
        }

        private static string Chat(string content) => new JObject
        {
            ["done"] = true, ["done_reason"] = "stop",
            ["message"] = new JObject { ["role"] = "assistant", ["content"] = content }
        }.ToString();

        /// <summary>固定の送信先・文面だけの要求、モデル出力を適用前に確認できることを検証します。</summary>
        [Test]
        public void Intent_IsOnlyAProposal()
        {
            using var f = new VlatKeyformPreviewFixture(true);
            VlatKeyformDragTests.Prepare(f, true);
            var original = f.Session.ContentFingerprint;
            using var edit = f.Preview.BeginAutoAdjustment();
            var request = VlatOllamaAdjustment.Request("qwen3:0.6b", Text);
            using var handler = new LocalHandler { Response = Chat(Valid) };
            var intent = VlatOllamaAdjustment.Send(handler, request, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(handler.Uri.AbsoluteUri, Is.EqualTo("http://127.0.0.1:11434/api/chat"));
            var body = JObject.Parse(handler.Body);
            Assert.That((string)body["messages"][1]["content"], Is.EqualTo(Text));
            var list = body["format"]["properties"]["変更"];
            Assert.That((int)list["maxItems"], Is.EqualTo(5));
            Assert.That(((JArray)list["items"]["properties"]["操作"]["enum"]).Count, Is.EqualTo(10));
            Assert.That((bool)body["stream"], Is.False);
            Assert.That(body["messages"][1]["images"], Is.Null);
            Assert.That(request, Does.Not.Contain(f.Source.name).And.Not.Contain(f.Mesh.name).And.Not.Contain(f.DirectoryPath));
            Assert.That(intent.Width, Is.EqualTo(-5));
            edit.Propose(intent, 1);
            Assert.That(edit.CanApply, Is.True);
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(original));
            // 任意の追加試験。システム指示に含まれる例とは別の文を使用する。
            var local = Environment.GetEnvironmentVariable("KAKUDOLL_TEST_OLLAMA");
            if (string.IsNullOrEmpty(local)) return;
            var live = VlatOllamaAdjustment.Generate(local, "横幅を7%狭めて", CancellationToken.None).GetAwaiter().GetResult();
            TestContext.WriteLine("Local Ollama → " + live.Description);
            Assert.That(live, Is.EqualTo(new VlatAdjustmentIntent(-7, 0, 0, 0, 0)));
            edit.Propose(live, 1);
            Assert.That(edit.Candidate.Area, Is.LessThan(edit.Source.Area));
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(original));
        }

        /// <summary>全方向の符号を検査し、順番の異なる複数の指示をまとめます。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void NamedChangesHaveFixedDirections(bool positive)
        {
            var names = positive ? new[] { "上へ移動", "横幅を広げる", "高さを伸ばす", "右へ移動", "あごを広げる" }
                : new[] { "下へ移動", "横幅を狭める", "高さを縮める", "左へ移動", "あごを細く" };
            var changes = new JArray();
            for (var i = 0; i < names.Length; i++)
                changes.Add(new JObject { ["操作"] = names[i], ["量"] = i + 1 });
            var content = new JObject { ["変更"] = changes };
            var intent = VlatOllamaAdjustment.Parse(Chat(content.ToString()));
            var sign = positive ? 1 : -1;
            Assert.That(intent, Is.EqualTo(new VlatAdjustmentIntent(2 * sign, 3 * sign, 5 * sign, 4 * sign, sign)));
        }

        /// <summary>範囲外、重複・欠落・未知の属性、文字列、余分な応答、無操作などを拒否します。</summary>
        [TestCase("range")]
        [TestCase("zero")]
        [TestCase("negative")]
        [TestCase("extra")]
        [TestCase("duplicate")]
        [TestCase("conflict")]
        [TestCase("unknown")]
        [TestCase("missing")]
        [TestCase("string")]
        [TestCase("trailing")]
        [TestCase("nonfinite")]
        [TestCase("nothing")]
        [TestCase("partial")]
        [TestCase("role")]
        [TestCase("tool")]
        public void MalformedModelOutputsAreRejected(string kind)
        {
            var invalid = kind switch
            {
                "range" => Valid.Replace("5", "16"),
                "zero" => Valid.Replace("5", "0"),
                "negative" => Valid.Replace("5", "-5"),
                "extra" => Valid.Replace("{", "{\"execute\":\"anything\","),
                "duplicate" => Valid.Replace("\"量\":5", "\"量\":1,\"量\":5"),
                "conflict" => Valid.Replace("]", ",{\"操作\":\"横幅を広げる\",\"量\":3}]"),
                "unknown" => Valid.Replace("横幅を狭める", "上書き"),
                "missing" => "{}",
                "string" => Valid.Replace("5", "\"5\""),
                "trailing" => Valid + "{}",
                "nonfinite" => Valid.Replace("5", "NaN"),
                "nothing" => "{\"変更\":[]}",
                _ => Valid
            };
            var chat = JObject.Parse(Chat(invalid));
            if (kind == "partial") chat["done"] = false;
            if (kind == "role") chat["message"]["role"] = "tool";
            if (kind == "tool") chat["message"]["tool_calls"] = new JArray();
            Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Parse(chat.ToString()));
        }

        /// <summary>対象外の操作や明示的な範囲外の量をローカルモデルへ送る前に止めます。</summary>
        [TestCase("選択した点の色を赤くして")]
        [TestCase("2%上げて、ファイルに保存")]
        [TestCase("幅を5%広げないで")]
        [TestCase("何も動かさないで")]
        [TestCase("２０％だけ上へ")]
        [TestCase("幅を2.5%狭く")]
        [TestCase("高さを − 6 % 伸ばして")]
        [TestCase("あごを少し短くして")]
        [TestCase("顎の長さを 5％ 縮めたい")]
        [TestCase("もう少し赤くして")]
        public void UnsupportedRequest(string text) =>
            Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Request("local", text));

        /// <summary>自由文の複数の割合のうち、ひとつでも提案から抜けた場合は適用を止めます。</summary>
        [Test]
        public void FreeFormRequiresExplicitPercentages()
        {
            const string instruction = "少しふっくら、横を６％増やして位置は下に 2 % ほど";
            Assert.That(VlatJapaneseAdjustment.TryParse(instruction, out _), Is.False);
            using var f = new VlatKeyformPreviewFixture(true);
            VlatKeyformDragTests.Prepare(f, true);
            var before = f.Session.ContentFingerprint;
            var window = VlatAutoAdjustWindow.Open(f.Preview, () => { }, () => { });
            try
            {
                window.UseIntent(new VlatAdjustmentIntent(6, 0, 0, 0, -2), instruction);
                Assert.That(window.CanApply, Is.True);
                Assert.Throws<ArgumentException>(() =>
                    window.UseIntent(new VlatAdjustmentIntent(6, 0, 0, 0, -3), instruction));
                Assert.That(window.CanApply, Is.False);
                Assert.That(window.NeedsChoice, Is.False);
                Assert.That(f.Session.ContentFingerprint, Is.EqualTo(before));
            }
            finally { window.Close(); }
        }

        /// <summary>定型文と送信前検査の回帰試験。環境変数でモデルを指定したときだけ、同じ例文で一致数も測ります。</summary>
        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator JapaneseInstructionSurvey()
        {
            var samples = new (string Text, VlatAdjustmentIntent Expected)[]
            {
                ("横幅を7%狭めて", new VlatAdjustmentIntent(-7, 0, 0, 0, 0)),
                ("横幅を9%広げて", new VlatAdjustmentIntent(9, 0, 0, 0, 0)),
                ("高さを4%短く", new VlatAdjustmentIntent(0, -4, 0, 0, 0)),
                ("上に2％動かして", new VlatAdjustmentIntent(0, 0, 0, 0, 2)),
                ("あごの幅を少し細くして", new VlatAdjustmentIntent(0, 0, -3, 0, 0)),
                ("少しだけ右へ", new VlatAdjustmentIntent(0, 0, 0, 3, 0)),
                ("左へ4％動かして", new VlatAdjustmentIntent(0, 0, 0, -4, 0)),
                ("幅を2%縮めて、1%下に", new VlatAdjustmentIntent(-2, 0, 0, 0, -1)),
                ("何も動かさないで", new VlatAdjustmentIntent(0, 0, 0, 0, 0)),
                ("幅はそのままで、高さだけ3％伸ばして", new VlatAdjustmentIntent(0, 3, 0, 0, 0)),
                ("３％だけもっと細身にしたい", new VlatAdjustmentIntent(-3, 0, 0, 0, 0)),
                ("ふっくらした感じに横幅を6%増やして", new VlatAdjustmentIntent(6, 0, 0, 0, 0)),
                ("全体の縦の長さを2%伸ばしたい", new VlatAdjustmentIntent(0, 2, 0, 0, 0)),
                ("もう少し縦に縮めてほしい", new VlatAdjustmentIntent(0, -3, 0, 0, 0)),
                ("下半分のシルエットだけ4%広く", new VlatAdjustmentIntent(0, 0, 4, 0, 0)),
                ("顎のあたりを6%シャープにしたい", new VlatAdjustmentIntent(0, 0, -6, 0, 0)),
                ("選択したところを右に5%ずらす", new VlatAdjustmentIntent(0, 0, 0, 5, 0)),
                ("左にちょっと移動してくれる？", new VlatAdjustmentIntent(0, 0, 0, -3, 0)),
                ("位置を3％上にお願い", new VlatAdjustmentIntent(0, 0, 0, 0, 3)),
                ("選んでいる箇所を下方向へ6%移して", new VlatAdjustmentIntent(0, 0, 0, 0, -6)),
                ("横に4％広げ、2％上にずらしたい", new VlatAdjustmentIntent(4, 0, 0, 0, 2)),
                ("幅を5%広げないで", new VlatAdjustmentIntent(0, 0, 0, 0, 0)),
                ("選択した点の色を赤くして", new VlatAdjustmentIntent(0, 0, 0, 0, 0)),
                ("横幅を12%だけ狭くしてください", new VlatAdjustmentIntent(-12, 0, 0, 0, 0)),
                ("少しだけ縦に長く", new VlatAdjustmentIntent(0, 3, 0, 0, 0)),
            };
            var model = Environment.GetEnvironmentVariable("KAKUDOLL_TEST_OLLAMA_SURVEY");
            int localCount = 0, blocked = 0, sent = 0, matched = 0, conflicts = 0, rejected = 0;
            foreach (var sample in samples)
            {
                var canCheck = VlatJapaneseAdjustment.TryParse(sample.Text, out var local);
                if (canCheck)
                {
                    localCount++;
                    Assert.That(local, Is.EqualTo(sample.Expected), sample.Text);
                }
                if (sample.Expected.Equals(default(VlatAdjustmentIntent)))
                {
                    Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Request("local", sample.Text));
                    blocked++;
                    continue;
                }
                Assert.DoesNotThrow(() => VlatOllamaAdjustment.Request("local", sample.Text));
                if (string.IsNullOrEmpty(model)) continue;
                sent++;
                var task = VlatOllamaAdjustment.Generate(model, sample.Text, CancellationToken.None);
                while (!task.IsCompleted) yield return null;
                try
                {
                    var response = task.GetAwaiter().GetResult();
                    if (response.Equals(sample.Expected)) matched++;
                    else
                    {
                        if (canCheck) conflicts++;
                        TestContext.WriteLine($"Mismatch {sample.Text} → {response.Description}");
                    }
                }
                catch (ArgumentException) { rejected++; TestContext.WriteLine("No proposal " + sample.Text); }
            }
            Assert.That(blocked, Is.EqualTo(3));
            Assert.That(localCount, Is.GreaterThanOrEqualTo(20));
            TestContext.WriteLine($"Survey local={localCount} blocked={blocked} sent={sent} matched={matched} conflicts={conflicts} rejected={rejected}");
        }

        /// <summary>大きすぎる応答や転送、クラウド指定・URL を受け付けません。</summary>
        [Test]
        public void RequestLimitsAndRedirects()
        {
            Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Request("example:cloud", Text));
            Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Request("https://example.com", Text));
            Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Request("local", new string('x', 401)));
            using var handler = new LocalHandler { Response = new string('x', 65537) };
            void Send() => VlatOllamaAdjustment.Send(handler, "{}", CancellationToken.None).GetAwaiter().GetResult();
            Assert.Throws<InvalidDataException>(Send);
            handler.Status = HttpStatusCode.Redirect;
            Assert.Throws<InvalidOperationException>(Send);
            Assert.Catch<OperationCanceledException>(() => VlatOllamaAdjustment.Send(handler, "{}", new CancellationToken(true)).GetAwaiter().GetResult());
        }
    }
}
