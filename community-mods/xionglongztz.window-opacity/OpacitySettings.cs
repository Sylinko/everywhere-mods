using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Configuration;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 持久化的窗口透明度设置模型。
/// </summary>
public sealed class OpacitySettings : ObservableObject
{
    /// <summary>关闭：窗口保持宿主默认的完全不透明外观。</summary>
    public const int StateOff = 0;

    /// <summary>失焦时变暗：窗口失去焦点时变为设定的透明度，恢复焦点时恢复不透明。</summary>
    public const int StateDimWhenUnfocused = 1;

    /// <summary>始终透明：无论窗口是否有焦点都保持设定的透明度。</summary>
    public const int StateAlwaysTransparent = 2;

    /// <summary>按钮状态总数（点击按钮在三种状态间循环）。</summary>
    public const int StateCount = 3;

    /// <summary>透明度下限（百分比）。</summary>
    public const int MinPercent = 50;

    /// <summary>透明度上限（百分比）。</summary>
    public const int MaxPercent = 100;

    /// <summary>每次滚轮调整的步长（百分比）。</summary>
    public const int StepPercent = 5;

    /// <summary>默认透明度（百分比）。</summary>
    public const int DefaultPercent = 70;

    private int _state;
    private int _opacityPercent = DefaultPercent;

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

    /// <summary>
    /// 返回点击按钮后的下一个状态（0 → 1 → 2 → 0）。
    /// </summary>
    /// <param name="state">当前状态。</param>
    public static int GetNextState(int state) =>
        (Math.Clamp(state, StateOff, StateAlwaysTransparent) + 1) % StateCount;

    /// <summary>
    /// 把透明度百分比钳位到允许的范围（50–100）。
    /// </summary>
    /// <param name="percent">待钳位的透明度百分比。</param>
    public static int ClampPercent(int percent) => Math.Clamp(percent, MinPercent, MaxPercent);

    /// <summary>
    /// 把可能被手工编辑越界的状态与透明度钳位回合法范围。
    /// </summary>
    public void Normalize()
    {
        State = Math.Clamp(State, StateOff, StateAlwaysTransparent);
        OpacityPercent = ClampPercent(OpacityPercent);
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