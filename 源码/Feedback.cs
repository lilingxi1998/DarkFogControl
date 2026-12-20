using BepInEx.Logging;
using UXAssist.UI;

namespace DarkFogControl
{
    // 保留各模块自己的日志源及其生命周期，先记录消息，再显示无声提示。
    internal static class Feedback
    {
        internal static void Report(string message, ManualLogSource log)
        {
            log?.LogInfo(message);
            UIRealtimeTip.Popup(message, sound: false);
        }
    }
}
