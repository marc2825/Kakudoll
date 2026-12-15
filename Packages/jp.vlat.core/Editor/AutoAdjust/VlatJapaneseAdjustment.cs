using System;
using System.Text;
using System.Text.RegularExpressions;

namespace VLat.Editor.Authoring
{
    // よく使う短い指示をオフラインで解釈する。文全体が扱える場合だけ採用する。
    internal static class VlatJapaneseAdjustment
    {
        private static readonly Regex Amount = new Regex(@"([0-9]{1,2})%(?:だけ|ほど)?");
        private static readonly Regex Action = new Regex(
            @"^(?:(?<whole>全体|選択範囲|選んだ部分|選択したところ|選んでいる箇所)(?:を|の)?)?" +
            @"(?<position>位置を)?(?:(?<part>横幅|横|幅|縦幅|縦(?:の長さ)?|高さ|(?:あご|顎|下側|下半分)(?:の(?:輪郭|シルエット|あたり|幅))?)" +
            @"(?:だけ)?(?:を|に)?)?(?:もっと)?" +
            @"(?<change>広く|広げ|太く|大きく|狭く|狭め|細く|細身に|小さく|尖らせ|シャープに|長く|短く|伸ばす|伸ばし|縮め|高く|低く|" +
            @"上げ|下げ|[左右上下](?:方向)?(?:へ|に)?(?:動かし|動かす|ずらし|ずらす|寄せ|移動|移し)?)" +
            @"(?:する|して|したい|したいです|たい|たいです|て|る|にして)?(?:ください|ほしい|お願い|くれる)?$");

        internal static bool TryParse(string text, out VlatAdjustmentIntent intent)
        {
            intent = default;
            if (string.IsNullOrWhiteSpace(text) || text.Length > 400) return false;
            var input = Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", "").TrimEnd('。', '.', '!', '?');
            var values = new int[5];
            foreach (var clause in Regex.Split(input, @"[、,。]|そして"))
            {
                var amounts = Amount.Matches(clause);
                if (amounts.Count > 1) return false;
                var magnitude = amounts.Count == 1 ? int.Parse(amounts[0].Groups[1].Value)
                    : Regex.IsMatch(clause, "少し|すこし|ちょっと|わずか") ? 3 : 6;
                if (magnitude < 1 || magnitude > 15) return false;
                var body = Regex.Replace(Amount.Replace(clause, ""), @"(?:もう)?(?:少し|すこし|ちょっと|わずかに)(?:だけ)?|^だけ|ほど", "");
                var match = Action.Match(body);
                if (!match.Success) return false;
                var part = match.Groups["part"].Value;
                var verb = match.Groups["change"].Value;
                var isMove = "左右上下".IndexOf(verb[0]) >= 0;
                if (match.Groups["position"].Success && (!isMove || part.Length != 0)) return false;
                if (part.Length == 0 && match.Groups["whole"].Success && (verb == "大きく" || verb == "小さく"))
                {
                    if (values[0] != 0 || values[1] != 0) return false;
                    values[0] = values[1] = verb == "大きく" ? magnitude : -magnitude;
                    continue;
                }
                int field, sign;
                if (part == "高さ" && (verb == "上げ" || verb == "下げ"))
                {
                    field = 1;
                    sign = verb == "上げ" ? 1 : -1;
                }
                else if (isMove)
                {
                    if (part.Length != 0) return false;
                    field = verb[0] == '右' || verb[0] == '左' ? 3 : 4;
                    sign = verb[0] == '右' || verb[0] == '上' ? 1 : -1;
                }
                else
                {
                    var vertical = Regex.IsMatch(verb, "長く|短く|伸ば|縮め|高く|低く");
                    if (Regex.IsMatch(part, "あご|顎|下側|下半分"))
                    {
                        // 現在扱えるのは下側の幅だけ。顎の長さを変える指示を幅に置き換えない。
                        if (!Regex.IsMatch(verb, "広|狭|太|細|尖らせ|シャープ")) return false;
                        field = 2;
                    }
                    else if (Regex.IsMatch(part, "縦|高さ") || part.Length == 0 && vertical) field = 1;
                    else if (part.Length != 0 || Regex.IsMatch(verb, "広|狭|太|細")) field = 0;
                    else return false;
                    if ((verb == "尖らせ" || verb == "シャープに") && field != 2) return false;
                    sign = Regex.IsMatch(verb, "広|太|大きく|長く|高く|伸ば") ? 1 : -1;
                }
                if (values[field] != 0) return false;
                values[field] = sign * magnitude;
            }
            intent = new VlatAdjustmentIntent(values[0], values[1], values[2], values[3], values[4]);
            return true;
        }
    }
}
