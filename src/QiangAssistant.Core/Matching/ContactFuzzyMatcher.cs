namespace QiangAssistant.Core;

/// <summary>
/// 联系人模糊匹配器：错别字 + 模糊音（语音输入「张小明」→「张晓明」、拼音输入 zhang/xiao 同音）。
/// 评分维度：全等 &gt; 包含 &gt; 逐字拼音全同 &gt; 模糊音归并后全同 &gt; 拼音编辑距离 &gt; 原文编辑距离。
/// 拼音来自 PinyinHelper（Windows IME 反查，可选）；不可用时只剩原文编辑距离与包含匹配。
/// </summary>
public static class ContactFuzzyMatcher
{
    /// <summary>取前 max 个、分数 ≥ threshold 的候选（降序）。</summary>
    public static List<(string Name, double Score)> Rank(
        string query, IEnumerable<string> candidates, double threshold = 0.5, int max = 8)
    {
        var scored = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => (Name: c.Trim(), Score: Score(query, c)))
            .Where(x => x.Score >= threshold)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Name.Length)
            .Take(max)
            .ToList();
        return scored;
    }

    /// <summary>
    /// 唯一性判定（自动操作的前提）：最高分 ≥0.75 且领先第二名 ≥0.15 → 可自动操作；
    /// 否则必须把候选列给用户选（发消息场景绝不猜）。
    /// </summary>
    public static bool IsUniquePick(IReadOnlyList<(string Name, double Score)> ranked)
    {
        if (ranked.Count == 0) return false;
        var top = ranked[0].Score;
        var second = ranked.Count > 1 ? ranked[1].Score : 0;
        return top >= 0.75 && top - second >= 0.15;
    }

    /// <summary>相似度 0~1。</summary>
    public static double Score(string query, string candidate)
    {
        var q = Normalize(query);
        var c = Normalize(candidate);
        if (q.Length == 0 || c.Length == 0) return 0;
        if (q.Equals(c, StringComparison.OrdinalIgnoreCase)) return 1.0;

        double best = 0;

        // 1) 子串包含（微信搜索面板里名字常带备注后缀）
        if (c.Contains(q, StringComparison.OrdinalIgnoreCase))
            best = Math.Max(best, 0.75 + 0.2 * Math.Min(1.0, (double)q.Length / c.Length));
        if (q.Contains(c, StringComparison.OrdinalIgnoreCase))
            best = Math.Max(best, 0.7);

        // 2) 逐字拼音对比（长度相同才做全对齐）。多音字任一读音对上即可
        //   （曾=ceng/zeng、长=chang/zhang、仔=zai/zi——姓氏与昵称多音字真实存在）
        if (PinyinHelper.Available && q.Length == c.Length)
        {
            double exact = 0, canon = 0, count = 0;
            bool minReached = true;
            for (int i = 0; i < q.Length; i++)
            {
                var rqs = PinyinHelper.LookupAll(q[i]);
                var rcs = PinyinHelper.LookupAll(c[i]);
                if (rqs.Count == 0 || rcs.Count == 0) { minReached = false; break; }
                count++;
                if (rqs.Any(rq => rcs.Any(rc => rq.Equals(rc, StringComparison.OrdinalIgnoreCase))))
                { exact += 1; canon += 1; continue; }
                if (rqs.Any(rq => rcs.Any(rc => CanonicalSyllable(rq) == CanonicalSyllable(rc))))
                { canon += 1; continue; }
                minReached = false;
            }
            if (minReached && count > 0)
            {
                if (exact == count) best = Math.Max(best, 0.95);      // 同音不同字（语音输入典型错误）
                else if (canon == count) best = Math.Max(best, 0.85); // 模糊音（zhang/xiao 级别）
            }
        }

        // 2.5) 拼音串前缀：查询拼音是候选拼音的前缀（用户只说了名字开头，如 wangwu ↔ 王五094…）
        if (PinyinHelper.Available)
        {
            var pq = PinyinHelper.GetPinyin(q);
            var pc = PinyinHelper.GetPinyin(c);
            if (pq.Length >= 3 && pc.Length > 0)
            {
                if (pc.Equals(pq, StringComparison.OrdinalIgnoreCase)) best = Math.Max(best, 0.9);
                else if (pc.StartsWith(pq, StringComparison.OrdinalIgnoreCase) || pq.StartsWith(pc, StringComparison.OrdinalIgnoreCase))
                    best = Math.Max(best, 0.55 + 0.3 * Math.Min(pq.Length, pc.Length) / (double)Math.Max(pq.Length, pc.Length));
            }
        }

        // 3) 拼音串编辑距离（长度不齐或部分字缺拼音）
        if (PinyinHelper.Available)
        {
            var pq = CanonicalSyllable(PinyinHelper.GetPinyin(q));
            var pc = CanonicalSyllable(PinyinHelper.GetPinyin(c));
            if (pq.Length > 0 && pc.Length > 0)
            {
                var d = Levenshtein(pq, pc);
                best = Math.Max(best, 0.75 * (1.0 - (double)d / Math.Max(pq.Length, pc.Length)));
            }
        }

        // 4) 原文编辑距离（拼音不可用时的保底）
        var rd = Levenshtein(q, c);
        best = Math.Max(best, 0.7 * (1.0 - (double)rd / Math.Max(q.Length, c.Length)));

        return Math.Min(1.0, best);
    }

    /// <summary>
    /// 模糊音归并（口语/方言常用混淆对）：
    /// 声母 zh→z、ch→c、sh→s、h→f、l→n；韵母 iang→ian、uang→uan、ang→an、eng→en、ing→in。
    /// </summary>
    public static string CanonicalSyllable(string pinyin)
    {
        var s = pinyin.ToLowerInvariant().Trim();
        if (s.Length == 0) return s;
        foreach (var (from, to) in new[] { ("zh", "z"), ("ch", "c"), ("sh", "s") })
        {
            if (s.StartsWith(from)) { s = to + s[from.Length..]; break; }
        }
        if (s[0] == 'h') s = 'f' + s[1..];
        else if (s[0] == 'l') s = 'n' + s[1..];
        foreach (var (from, to) in new[] { ("iang", "ian"), ("uang", "uan"), ("ang", "an"), ("eng", "en"), ("ing", "in") })
        {
            if (s.EndsWith(from)) { s = s[..^from.Length] + to; break; }
        }
        return s;
    }

    private static string Normalize(string s) =>
        (s ?? "").Replace(" ", "").Replace("\u00a0", "").Replace("·", "").Trim();

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
