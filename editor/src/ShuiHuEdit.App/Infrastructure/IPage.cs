using System;

namespace ShuiHuEdit.App.Infrastructure
{
    /// <summary>
    /// 一个可导航页面的契约。每个主页面（存档/道具/人物编辑/关卡编辑/设置/关于）实现它。
    ///
    /// <para>页面自己负责：加载哪个 Core 对象、内部三栏/右栏布局、脏标记、写入/恢复动作。
    /// 壳（ShellWindow）只负责：左导航、工具条（游戏目录 + 文件下拉）、状态栏、页面切换。</para>
    /// </summary>
    public interface IPage
    {
        /// <summary>页面标题（内容区顶部显示，也用于导航）。</summary>
        string Title { get; }

        /// <summary>副标题（可选，显示在标题右侧的灰色小字）。</summary>
        string Subtitle { get; }

        /// <summary>是否有未落盘的修改。</summary>
        bool IsDirty { get; }

        /// <summary>状态栏「上下文统计」文本（页面自己概括当前数据规模）。</summary>
        string ContextStatus { get; }

        /// <summary>页面状态变化（脏标记 / 上下文统计），壳据此刷新状态栏。</summary>
        event EventHandler StateChanged;

        /// <summary>导航切到本页时调用（懒加载/刷新可用）。</summary>
        void OnActivated();

        /// <summary>离开本页时调用（不要在这里偷偷写盘）。</summary>
        void OnDeactivated();

        /// <summary>游戏目录被重新选择/刷新后调用：页面重新发现文件。</summary>
        void OnDirectoryChanged();

        /// <summary>丢弃内存改动，从磁盘重读（脏时由壳先确认）。</summary>
        void Reload();

        /// <summary><c>false</c> = 工具条「写入」按钮对本页禁用（只读页）。</summary>
        bool CanWrite { get; }

        /// <summary>工具条「写入」按钮文字（如「写入存档」）。</summary>
        string WriteLabel { get; }

        /// <summary>执行写入（内部必须走「干跑预览 → 确认 → 备份 → 原子写 → 重读校验」）。返回是否真的写入。</summary>
        bool RequestWrite();

        /// <summary>执行恢复（打开备份选择子窗并恢复）。返回是否执行了恢复。</summary>
        bool RequestRestore();
    }
}