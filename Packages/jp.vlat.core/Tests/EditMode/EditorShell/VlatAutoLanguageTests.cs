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
        private const string Valid = "{\"width\":-5,\"height\":0,\"lowerWidth\":0,\"right\":0,\"up\":0}";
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
        public void OfflineRejectsUnknown(string text) => Assert.That(VlatJapaneseAdjustment.TryParse(text, out _), Is.False);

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
            Assert.That(((JArray)body["format"]["required"]).Count, Is.EqualTo(5));
            Assert.That((bool)body["stream"], Is.False);
            Assert.That(body["messages"][1]["images"], Is.Null);
            Assert.That(request, Does.Not.Contain(f.Source.name).And.Not.Contain(f.Mesh.name).And.Not.Contain(f.DirectoryPath));
            Assert.That(intent.Width, Is.EqualTo(-5));
            edit.Propose(intent, 1);
            Assert.That(edit.CanApply, Is.True);
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(original));
            // 任意の追加試験。指定がある場合だけ、同じ固定例を実際のローカルモデルにも送る。
            var local = Environment.GetEnvironmentVariable("KAKUDOLL_TEST_OLLAMA");
            if (string.IsNullOrEmpty(local)) return;
            var live = VlatOllamaAdjustment.Generate(local, Text, CancellationToken.None).GetAwaiter().GetResult();
            TestContext.WriteLine("Local Ollama → " + live.Description);
            Assert.That(live.Width, Is.LessThan(0));
            edit.Propose(live, 1);
            Assert.That(edit.Candidate.Area, Is.LessThan(edit.Source.Area));
            Assert.That(f.Session.ContentFingerprint, Is.EqualTo(original));
        }

        /// <summary>範囲外、重複・欠落・未知の属性、文字列、余分な応答、無操作などを拒否します。</summary>
        [TestCase("range")]
        [TestCase("extra")]
        [TestCase("duplicate")]
        [TestCase("missing")]
        [TestCase("string")]
        [TestCase("trailing")]
        [TestCase("nonfinite")]
        [TestCase("nothing")]
        [TestCase("partial")]
        [TestCase("tool")]
        public void MalformedModelOutputsAreRejected(string kind)
        {
            var invalid = kind switch
            {
                "range" => Valid.Replace("-5", "-16"),
                "extra" => Valid.Replace("{", "{\"execute\":\"anything\","),
                "duplicate" => Valid.Replace("{", "{\"up\":1,"),
                "missing" => "{}",
                "string" => Valid.Replace("-5", "\"-5\""),
                "trailing" => Valid + "{}",
                "nonfinite" => Valid.Replace("-5", "NaN"),
                "nothing" => Valid.Replace("-5", "0"),
                _ => Valid
            };
            var chat = JObject.Parse(Chat(invalid));
            if (kind == "partial") chat["done"] = false;
            if (kind == "tool") chat["message"]["tool_calls"] = new JArray();
            Assert.Throws<ArgumentException>(() => VlatOllamaAdjustment.Parse(chat.ToString()));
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
