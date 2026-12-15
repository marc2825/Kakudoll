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
        // 同じ項目の正・負の順。符号の解釈はここで行い、モデルには方向を名前で選ばせる。
        private static readonly string[] Operations =
        {
            "横幅を広げる", "横幅を狭める", "高さを伸ばす", "高さを縮める", "あごを広げる", "あごを細く",
            "右へ移動", "左へ移動", "上へ移動", "下へ移動"
        };
        private const string Instructions =
            "選択した形にどういう変更をするか日本語の依頼から判断し、必要な操作だけを列挙します。量は変化の割合（1～15 の整数）です。%指定は数値をそのまま使い、指定がなければ「ちょっと」「少し」は3、普通は6です。下側の輪郭幅だけを変えるときはあごの操作を選びます。位置の変更は移動です。否定、無関係、変更不要、不明の場合は空の配列です。\n" +
            "例\n" +
            "縦を短くして→{\"変更\":[{\"操作\":\"高さを縮める\",\"量\":6}]}\n" +
            "下側をちょっとシャープに→{\"変更\":[{\"操作\":\"あごを細く\",\"量\":3}]}\n" +
            "6%だけ左に寄せて→{\"変更\":[{\"操作\":\"左へ移動\",\"量\":6}]}\n" +
            "少し上げて、横に8%太く→{\"変更\":[{\"操作\":\"上へ移動\",\"量\":3},{\"操作\":\"横幅を広げる\",\"量\":8}]}\n" +
            "塗り替えたい→{\"変更\":[]}\n" +
            "次のスキーマに対応する JSON のみを返してください。";

        // 定型文と照合できない依頼でも、明記された割合を無視した候補は表示しない。
        internal static void CheckAmounts(string instruction, VlatAdjustmentIntent? proposal = null)
        {
            var text = instruction.Normalize(NormalizationForm.FormKC);
            var intent = proposal.GetValueOrDefault();
            foreach (Match number in Regex.Matches(text, @"([+−-]?\s*[0-9.]+)\s*%"))
            {
                if (!int.TryParse(number.Groups[1].Value.Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var amount) || amount < 1 || amount > 15)
                    throw new ArgumentException("割合は 1～15% の整数で指定してください。");
                if (proposal.HasValue && Math.Abs(intent.Width) != amount && Math.Abs(intent.Height) != amount &&
                    Math.Abs(intent.LowerWidth) != amount && Math.Abs(intent.Right) != amount && Math.Abs(intent.Up) != amount)
                    throw new ArgumentException("指示した割合がモデルの提案にありません。方向と量を分けて指定してください。");
            }
        }

        internal static string Request(string model, string instruction)
        {
            if (model == null || !Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}(:[a-zA-Z0-9][a-zA-Z0-9._-]{0,63})?\z") ||
                model.IndexOf("cloud", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new ArgumentException("ローカルに用意した Ollama のモデル名を指定してください。");
            if (string.IsNullOrWhiteSpace(instruction) || instruction.Length > 400)
                throw new ArgumentException("調整の指示を 400 文字以内で入力してください。");
            // 形状の提案に変換できない明示的な依頼を、別の操作に読み替えさせない。
            var text = Regex.Replace(instruction.Normalize(NormalizationForm.FormKC), @"\s+", "");
            if (Regex.IsMatch(text, @"色を|配色|色替|色相|[赤青白黒]く|マテリアル|テクスチャ|透明度|シェーダー|保存|削除|ファイル|実行"))
                throw new ArgumentException("形の調整だけを指定してください。色や透明度は「属性」で変更できます。");
            if (Regex.IsMatch(text, @"ないで|たくない|しない|さない|なくていい|変更不要|何も.{0,10}ない"))
                throw new ArgumentException("変更したい項目だけを、方向と量で指定してください。");
            if (Regex.IsMatch(text, @"(?:あご|顎)(?:の(?:長さ|高さ))?(?:だけ)?(?:を)?(?:少し|ちょっと|[0-9]+%)*(?:長く|短く|伸ば|縮め)"))
                throw new ArgumentException("あごの指定は下側の幅に対応します。長さを変える場合は対象を選んで「高さ」を指定してください。");
            CheckAmounts(instruction);

            var operation = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["操作"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Operations) },
                    ["量"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 15 }
                },
                ["required"] = new JArray("操作", "量"),
                ["additionalProperties"] = false
            };
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["変更"] = new JObject { ["type"] = "array", ["maxItems"] = 5, ["items"] = operation }
                },
                ["required"] = new JArray("変更"),
                ["additionalProperties"] = false
            };
            return new JObject
            {
                ["model"] = model, ["stream"] = false, ["think"] = false,
                ["format"] = schema, ["options"] = new JObject { ["temperature"] = 0, ["num_predict"] = 180 },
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
                    reply["done_reason"] != null && !JToken.DeepEquals(reply["done_reason"], new JValue("stop")) ||
                    !(reply["message"] is JObject message) || message["content"]?.Type != JTokenType.String ||
                    !JToken.DeepEquals(message["role"], new JValue("assistant")) ||
                    message["tool_calls"] != null || reply["error"] != null)
                    throw new JsonReaderException();
                var content = ReadObject((string)message["content"]);
                if (content.Count != 1 || !(content["変更"] is JArray changes) || changes.Count > 5)
                    throw new JsonReaderException();
                if (changes.Count == 0)
                    throw new ArgumentException("モデルから変更の提案がありません。方向や量を具体的に指定してください。");
                var fields = new int[5];
                foreach (var item in changes)
                {
                    if (!(item is JObject op) || op.Count != 2 || op["操作"]?.Type != JTokenType.String ||
                        op["量"]?.Type != JTokenType.Integer || !int.TryParse(op["量"].ToString(), out var amount) ||
                        amount < 1 || amount > 15)
                        throw new JsonReaderException();
                    var code = Array.IndexOf(Operations, (string)op["操作"]);
                    if (code < 0 || fields[code / 2] != 0) throw new JsonReaderException();
                    fields[code / 2] = code % 2 == 0 ? amount : -amount;
                }
                var intent = new VlatAdjustmentIntent(fields[0], fields[1], fields[2], fields[3], fields[4]);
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
