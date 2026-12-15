using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VLat.Editor.Authoring
{
    // 固定のループバックのみ。プロキシ・リダイレクト・自動ダウンロード・画像添付は使わない。
    internal static class VlatOllamaAdjustment
    {
        internal const string Endpoint = "http://127.0.0.1:11434/api/chat";
        private const int MaxBytes = 64 * 1024;
        private static readonly string[] Names = { "width", "height", "lowerWidth", "right", "up" };
        private const string Instructions = "Translate the requested change of a selected region in screen space to JSON. " +
            "Use integer percentages from -15 to 15. Set unspecified fields to 0. " +
            "width: wider positive, narrower negative. height: taller positive, shorter negative. " +
            "lowerWidth: widen only the bottom positive, taper the chin negative. " +
            "right: move right positive, left negative. up: move up positive, down negative. " +
            "A slight change is 3, normal is 6. For unclear or unrelated requests set all to 0. " +
            "Example: 横幅を5%狭く => {\"width\":-5,\"height\":0,\"lowerWidth\":0,\"right\":0,\"up\":0}. " +
            "Reply with exactly one object matching this schema: ";

        internal static string Request(string model, string instruction)
        {
            if (model == null || !Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}(:[a-zA-Z0-9][a-zA-Z0-9._-]{0,63})?\z") ||
                model.IndexOf("cloud", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new ArgumentException("ローカルに用意した Ollama のモデル名を指定してください。");
            if (string.IsNullOrWhiteSpace(instruction) || instruction.Length > 400)
                throw new ArgumentException("調整の指示を 400 文字以内で入力してください。");

            var fields = new JObject();
            foreach (var name in Names)
                fields[name] = new JObject { ["type"] = "integer", ["minimum"] = -15, ["maximum"] = 15 };
            var schema = new JObject
            {
                ["type"] = "object", ["properties"] = fields,
                ["required"] = new JArray(Names), ["additionalProperties"] = false
            };
            return new JObject
            {
                ["model"] = model, ["stream"] = false, ["think"] = false,
                ["format"] = schema, ["options"] = new JObject { ["temperature"] = 0, ["num_predict"] = 160 },
                ["messages"] = new JArray(
                    new JObject { ["role"] = "system", ["content"] = Instructions + schema.ToString(Formatting.None) },
                    new JObject { ["role"] = "user", ["content"] = instruction })
            }.ToString(Formatting.None);
        }

        private static JObject ReadObject(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 10, DateParseHandling = DateParseHandling.None };
            var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new JsonReaderException();
            return result;
        }

        internal static VlatAdjustmentIntent Parse(string json)
        {
            try
            {
                if (string.IsNullOrEmpty(json) || json.Length > MaxBytes) throw new JsonReaderException();
                var reply = ReadObject(json);
                if (reply["done"]?.Type != JTokenType.Boolean || !(bool)reply["done"] ||
                    reply["done_reason"] != null && (string)reply["done_reason"] != "stop" ||
                    !(reply["message"] is JObject message) || message["content"]?.Type != JTokenType.String ||
                    message["tool_calls"] != null || reply["error"] != null)
                    throw new JsonReaderException();
                var content = ReadObject((string)message["content"]);
                if (content.Count != Names.Length) throw new JsonReaderException();
                int Field(string name)
                {
                    if (content[name]?.Type != JTokenType.Integer || !int.TryParse(content[name].ToString(), out var value))
                        throw new JsonReaderException();
                    return value;
                }
                var intent = new VlatAdjustmentIntent(Field("width"), Field("height"), Field("lowerWidth"), Field("right"), Field("up"));
                if (intent.Equals(default(VlatAdjustmentIntent)))
                    throw new ArgumentException("調整量がすべて 0 です。方向や量を具体的に指定してください。");
                return intent;
            }
            catch (JsonException)
            {
                throw new ArgumentException("モデルから有効な調整量を取得できませんでした。指示かモデルを変えてください。");
            }
        }

        internal static async Task<VlatAdjustmentIntent> Generate(string model, string instruction, CancellationToken token)
        {
            var body = Request(model, instruction);
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            return await Send(handler, body, token).ConfigureAwait(false);
        }

        internal static async Task<VlatAdjustmentIntent> Send(HttpMessageHandler handler, string body, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            using var client = new HttpClient(handler, false);
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Ollama が応答できません（HTTP {(int)response.StatusCode}）。モデル名と起動状態を確認してください。");
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var cancellation = timeout.Token.Register(stream.Dispose);
            var bytes = new byte[MaxBytes + 1];
            var used = 0;
            while (used < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes, used, bytes.Length - used, timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                used += read;
            }
            timeout.Token.ThrowIfCancellationRequested();
            if (used > MaxBytes) throw new InvalidDataException("モデルの応答が長すぎます。");
            return Parse(new UTF8Encoding(false, true).GetString(bytes, 0, used));
        }
    }
}
