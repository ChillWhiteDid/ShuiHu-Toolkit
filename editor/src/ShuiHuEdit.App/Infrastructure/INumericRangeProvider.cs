namespace ShuiHuEdit.App.Infrastructure
{
    /// <summary>
    /// 供通用数值滚轮行为读取某个输入单元的整数范围。
    /// 人物 / 道具页的 FieldEditor 直接实现；其它由 XAML / 代码挂接显式范围。
    /// </summary>
    public interface INumericRangeProvider
    {
        int Minimum { get; }
        int Maximum { get; }
    }
}
