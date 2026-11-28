namespace Netor.Sayinput.Domain.Models;

/// <summary>一次按键按下或松开。由平台监听写入，组合键逻辑在队列外计算。</summary>
public readonly record struct KeyEdge(string Key, bool IsDown, DateTimeOffset At);
