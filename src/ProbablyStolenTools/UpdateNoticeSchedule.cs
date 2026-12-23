namespace ProbablyStolenTools
{
    internal static class UpdateNoticeContent
    {
        internal const string Revision = ":20261222-beta-1";
        internal const float Duration = 8f;
        internal const string SummaryChinese = "闭店回溯；灯牌补丁优化；Beta版适配；独立工具箱。";
        internal const string SummaryEnglish = "Shutter rewind; signboard patch fixes; Beta support; standalone toolbox.";
        internal const string DetailsChinese = "闭店回溯：\n· 回溯内容现在包括卷帘门状态。\n· 电话对话结束后，不再误报“延时回调未结束”。\n---\n"
            + "顾客画面：\n· 回到节点后会补写顾客立绘的原始状态。\n---\n"
            + "模组兼容：\n· 更合理的灯牌：灯牌更新后，只要补丁还能用就不再弹「兼容补丁过时」；确实缺少接口时才提示，设置末尾「兼容性」仍可手动关闭。\n"
            + "· 酿酒拓展：回溯会恢复“流年”柜区的物品、位置、朝向和占格，不再出现柜内物品与占格对不上。\n---\n"
            + "游戏版本：\n· 通用版覆盖当前正式版和 Beta 的指定构建，具体版本以模组清单为准。\n· 回到上一天改为 F10，给新版原版的 F5 存档让路。\n· 垃圾倾倒场的隐藏储藏点里放了物品，现在也会跟着店铺一起恢复。\n---\n"
            + "独立工具箱：\n· 辅助功能已独立为“Shift 工具箱”模组，QuickSL 现只负责回溯。需要此前附带功能的玩家，需要前往创意工坊单独下载“Shift 工具箱”。";
        internal const string DetailsEnglish = "Shutter rewind:\n· Rewind now includes the shutter's state.\n· Finishing a phone call no longer reports a false 'pending delayed callback'.\n---\n"
            + "Customer visuals:\n· Returning to a checkpoint restores the customer portrait's original state.\n---\n"
            + "Mod compatibility:\n· Proper Signboards: after the signboard mod updates, the patch no longer calls itself outdated while it still works; it only warns when interfaces are actually missing. You can still turn it off under Compatibility at the end of QuickSL settings.\n"
            + "· Brewing Expansion: rewind restores the items, positions, orientations and occupied cells of the Liunian cabinets, so items no longer disagree with the cells they occupy.\n---\n"
            + "Game version:\n· See the mod manifest for the exact supported stable and Beta builds.\n· Use F10 to rewind to the previous day. Newer game builds use F5 to save.\n· Items left in the dumping ground's hidden stash are now restored along with the store.\n---\n"
            + "Separate toolbox:\n· Utility features now live in the separate Shift Toolbox mod, and QuickSL handles rewind only. If you used those features before, subscribe to Shift Toolbox on the Workshop.";
        internal static float Progress(float now, float until, float duration) =>
            float.IsNaN(now) || float.IsNaN(until) || duration <= 0 || float.IsNaN(duration)
                ? 0 : 1 - System.Math.Max(0, System.Math.Min(1, (until - now) / duration));
        internal static string[] Sections(string text)
        {
            var sections = new System.Collections.Generic.List<string>();
            var lines = new System.Collections.Generic.List<string>();
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim() == "---")
                {
                    if (lines.Count > 0) sections.Add(string.Join("\n", lines));
                    lines.Clear();
                }
                else if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
            }
            if (lines.Count > 0) sections.Add(string.Join("\n", lines));
            return sections.ToArray();
        }
    }
    internal sealed class UpdateNoticeSchedule
    {
        private string _shown;
        private float _readySince = -1, _visibleSince = -1;
        internal bool Acknowledged(string version, string persistedVersion) =>
            string.IsNullOrEmpty(version) || version == persistedVersion || version == _shown;
        internal bool Due(string version, string persistedVersion, bool ready, float now)
        {
            if (Acknowledged(version, persistedVersion)) return false;
            if (!ready) { _readySince = -1; return false; }
            if (_readySince < 0) _readySince = now;
            return now - _readySince >= .5f;
        }
        internal bool ConfirmVisible(bool visible, float now)
        {
            if (!visible) { _visibleSince = -1; return false; }
            if (_visibleSince < 0) _visibleSince = now;
            return now - _visibleSince >= 2f;
        }
        internal void Shown(string version) { _shown = version; _readySince = _visibleSince = -1; }
    }
}
