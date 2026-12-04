namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>
/// 拆 D-Bus 签名串。单个类型码是一个成员；<c>a</c> 与其元素类型是一个整体，
/// <c>(...)</c> 与 <c>{...}</c> 与其内部签名是一个整体。
/// 门户返回的 <c>(u a{sv})</c> 之类的结构体必须按成员切分，否则读值会错位。
/// </summary>
internal static class DBusSignatures
{
    /// <summary>把一段结构体内部签名拆成逐成员签名。</summary>
    public static IReadOnlyList<string> Split(string members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var parts = new List<string>();
        var index = 0;
        while (index < members.Length)
        {
            var start = index;
            index = Skip(members, index);
            parts.Add(members[start..index]);
        }

        return parts;
    }

    /// <summary>返回一个完整类型在 <paramref name="index"/> 起点的结束位置。</summary>
    public static int Skip(string text, int index)
    {
        var code = CharAt(text, index);
        if (code == 'a')
        {
            return Skip(text, index + 1);
        }

        if (code is '(' or '{')
        {
            var depth = 0;
            for (var i = index; i < text.Length; i++)
            {
                if (text[i] is '(' or '{')
                {
                    depth++;
                    continue;
                }

                if (text[i] is ')' or '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i + 1;
                    }
                }
            }

            throw new InvalidDataException("D-Bus 签名括号不配对：" + text);
        }

        if (code is '\0' or ')' or '}')
        {
            throw new InvalidDataException("D-Bus 签名在 " + index + " 处提前结束：" + text);
        }

        return index + 1;
    }

    private static char CharAt(string text, int index) =>
        index < text.Length
            ? text[index]
            : throw new InvalidDataException("D-Bus 签名在 " + index + " 处提前结束：" + text);
}
