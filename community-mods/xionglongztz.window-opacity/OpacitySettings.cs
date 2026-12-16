using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Configuration;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 持久化的窗口透明度设置模型。
/// </summary>
public sealed class OpacitySettings : ObservableObject
{
    private int _state;
    private int _opacityPercent = OpacityTitleBarButton.DefaultPercent;

    /// <summary>
    /// 获取或设置按钮状态：0 = 关闭，1 = 失焦时变暗，2 = 始终透明。
    /// </summary>
    public int State
    {
        get => _state;
        set => SetProperty(ref _state, value);
    }

    /// <summary>
    /// 获取或设置透明度百分比（50–100）。状态 1 与状态 2 共用这个值。
    /// </summary>
    public int OpacityPercent
    {
        get => _opacityPercent;
        set => SetProperty(ref _opacityPercent, value);
    }
}

/// <summary>
/// 提供显式的设置元数据（由源生成器实现）。
/// </summary>
[GeneratedSettingsDescriptor(typeof(OpacitySettings))]
public partial class OpacitySettingsDescriptors;

/// <summary>
/// 模组私有的 JSON 序列化上下文，避免触碰宿主的全局序列化缓存。
/// </summary>
[JsonSerializable(typeof(OpacitySettings))]
internal partial class OpacitySettingsJsonSerializerContext : JsonSerializerContext;