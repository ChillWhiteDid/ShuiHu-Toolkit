namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 通用错误码约定。
    ///
    /// 旧 C 实现大量使用「返回 0 = 成功、负值 = 具体错误」的约定，且各模块的负值含义不同
    /// （例如 save.h 的 -1 = 打不开、humanfile.h 的 -4 = 头/步长不对）。
    /// C# 重写**保留每个模块自己的错误码数值**（CLI/兼容性需要），
    /// 本类只放跨模块通用值，避免各模块各定义一份 0。
    /// </summary>
    public static class ShErr
    {
        /// <summary>成功。</summary>
        public const int Ok = 0;

        /// <summary>通用：参数非法 / 下标越界。</summary>
        public const int BadArg = -1;

        /// <summary>通用：值超范围。</summary>
        public const int OutOfRange = -2;
    }
}
