using System;

namespace SkydiveVoice
{
    internal static class TrackerTests
    {
        private static void Expect(ReadingTracker tracker, string input, string expected)
        {
            string actual = tracker.Observe(input);
            if (actual != expected)
                throw new Exception(String.Format("输入「{0}」，应朗读「{1}」，实际为「{2}」",
                    input, expected ?? "静默", actual ?? "静默"));
        }

        public static void Run()
        {
            bool rejected = false;
            try { new ReadingTracker(0); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            if (!rejected) throw new Exception("稳定帧数必须为正数");

            var tracker = new ReadingTracker(2);
            Expect(tracker, null, null);
            Expect(tracker, " ……！？ ", null);
            Expect(tracker, "正在", null);
            Expect(tracker, "正在加载", null);
            Expect(tracker, "", null);
            Expect(tracker, "正在加载", null);
            Expect(tracker, " 正 在 加载。 ", "正 在 加载。");
            Expect(tracker, "正在加载!", null);
            Expect(tracker, "\r\n", null);
            Expect(tracker, "正在加载", null);
            Expect(tracker, "正在加载", null);
            Expect(tracker, "正在加载，已完成", null);
            Expect(tracker, "正在加载。已完成。", "已完成。");
            Expect(tracker, "正在加载。已完成。", null);
            Expect(tracker, "正在加载。已完成。好！", null);
            Expect(tracker, "正在加载。已完成。好！", "好！");
            tracker.Reset();
            Expect(tracker, "正在加载。已完成。好！", null);
            Expect(tracker, "正在加载。已完成。好！", "正在加载。已完成。好！");

            var instant = new ReadingTracker(1);
            Expect(instant, "正在整理\n找到两条记录。", "正在整理\n找到两条记录。");
            Expect(instant, "找到两条记录！\r\n请检查结果。", "请检查结果。");
            Expect(instant, "请检查结果。", null);
            Expect(instant, "请检查结果，选好了吗？", "选好了吗？");
            Expect(instant, "请检查", null);
            Expect(instant, "请检查结果，选好了吗？下一步。", "下一步。");
            Expect(instant, "甲\n乙", "甲\n乙");
            Expect(instant, "乙\n丙", "丙");
            Expect(instant, "你好", "你好");
            Expect(instant, "好的", "好的");
            Expect(instant, "是", "是");
            Expect(instant, "否", "否");
            Expect(instant, "是。", null);
            Expect(instant, "否！", null);
            Expect(instant, "是的。", "是的。");

            instant.Reset();
            Expect(instant, "Version 1.5", "Version 1.5");
            Expect(instant, "version 1.5", "version 1.5");
            Expect(instant, "version 15", "version 15");
            Expect(instant, "version 16", "version 16");
            Expect(instant, "version 16. All done!", "All done!");
            Expect(instant, "version 16. All done?", null);

            instant.Reset();
            for (int i = 0; i < 9; i++) Expect(instant, i.ToString(), i.ToString());
            Expect(instant, "1", null);
            Expect(instant, "0", "0");
            instant.Reset();
            Expect(instant, "0", "0");
        }
    }
}
