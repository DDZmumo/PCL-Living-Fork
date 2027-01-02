// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;

namespace PCLLF.Agent.Core.Tools;

/// <summary>
/// Bounded text buffer that retains the leading head and trailing tail while eliding the middle,
/// preventing huge Minecraft logs or shell stdout streams from exhausting model context windows.
/// </summary>
public sealed class HeadTailTextBuffer
{
    private readonly int _headBudget;
    private readonly int _tailBudget;
    private readonly StringBuilder _head = new();
    private readonly char[] _tailRing;
    private int _tailWritePos;
    private int _tailCount;
    private long _totalChars;
    private long _omittedChars;

    public HeadTailTextBuffer(int maxTotalChars = 16_384)
    {
        if (maxTotalChars < 256)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalChars), "Buffer budget must be at least 256 characters.");
        }

        _headBudget = maxTotalChars / 3;
        _tailBudget = maxTotalChars - _headBudget;
        _tailRing = new char[_tailBudget];
    }

    public long TotalChars => _totalChars;
    public bool IsTruncated => _omittedChars > 0;

    public void Append(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return;

        int index = 0;
        if (_head.Length < _headBudget)
        {
            int takeHead = Math.Min(_headBudget - _head.Length, text.Length);
            _head.Append(text[..takeHead]);
            index += takeHead;
            _totalChars += takeHead;
        }

        if (index >= text.Length) return;

        ReadOnlySpan<char> remaining = text[index..];
        _totalChars += remaining.Length;

        foreach (char c in remaining)
        {
            if (_tailCount == _tailBudget)
            {
                _omittedChars++;
            }
            else
            {
                _tailCount++;
            }

            _tailRing[_tailWritePos] = c;
            _tailWritePos = (_tailWritePos + 1) % _tailBudget;
        }
    }

    public void AppendLine(string? line)
    {
        if (!string.IsNullOrEmpty(line))
        {
            Append(line.AsSpan());
        }

        Append("\n".AsSpan());
    }

    public override string ToString()
    {
        if (_tailCount == 0)
        {
            return _head.ToString();
        }

        var result = new StringBuilder(_head.Length + _tailCount + 96);
        result.Append(_head);

        if (_omittedChars > 0)
        {
            result.Append($"\n... [omitted {_omittedChars:N0} characters from middle; total {_totalChars:N0} chars] ...\n");
        }

        int start = (_tailWritePos - _tailCount + _tailBudget) % _tailBudget;
        if (start + _tailCount <= _tailBudget)
        {
            result.Append(_tailRing, start, _tailCount);
        }
        else
        {
            int firstPart = _tailBudget - start;
            result.Append(_tailRing, start, firstPart);
            result.Append(_tailRing, 0, _tailCount - firstPart);
        }

        return result.ToString();
    }
}
