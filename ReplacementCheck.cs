namespace AstraPrompt
{
    // 将采样时序与 Windows 控件分开，复核、粘贴、键入、整框替换共用同一套判据。
    internal sealed class ReplacementCheck
    {
        internal enum Result { Wait, Confirmed, TryWhole, Original, Reverted, Different, Unknown }
        private const int ObserveMs=5000, StableMs=1000, LimitMs=6500;
        private readonly string original, expected;
        private string previous, previousId;
        private long since, lastSample;
        private int consecutive;
        private bool canTryWhole, sawChange;

        internal ReplacementCheck(string original,string expected,bool allowWhole,bool alreadyObserved=false)
        {
            this.original=original;
            this.expected=expected;
            sawChange=alreadyObserved;
            canTryWhole=allowWhole && !alreadyObserved && !Matches(original,expected);
        }

        internal static bool Matches(string actual,string expected)
        {
            if (actual==expected) return true;
            // Chromium 可能用不换行空格表示普通空格。保留空格数量、段落、标点和代码。
            if (actual==null || actual.Length!=expected.Length) return false;
            for (int i=0;i<actual.Length;i++)
                if (actual[i]!=expected[i] && !(actual[i]=='\u00a0' && expected[i]==' ')) return false;
            return true;
        }

        internal Result Observe(long elapsed,string id,string actual,bool originalFocused)
        {
            // 不能把系统挂起或控件长时间无响应计为连续稳定。
            bool gap=elapsed-lastSample>StableMs;
            lastSample=elapsed;
            bool readable=id!=null && actual!=null;
            if (gap || !readable || !originalFocused || actual!=original ||
                (previousId!=null && previousId!=id)) canTryWhole=false;
            if (readable && actual!=original) sawChange=true;
            if (gap || !readable || id!=previousId || actual!=previous)
            {
                since=elapsed;
                consecutive=0;
            }
            previous=actual;
            previousId=id;
            consecutive++;
            bool stable=readable && consecutive>=3 && elapsed-since>=StableMs;
            bool match=readable && actual!=original && Matches(actual,expected);
            if (stable && match) return Result.Confirmed;
            if (elapsed<ObserveMs) return Result.Wait;
            // 临近截止时间才出现新文字时，给它完整的稳定观察期，但不无限等待。
            if (!stable) return readable && elapsed<LimitMs ? Result.Wait : Result.Unknown;
            if (actual!=original) return Result.Different;
            if (canTryWhole) return Result.TryWhole;
            return sawChange ? Result.Reverted : Result.Original;
        }
    }
}
