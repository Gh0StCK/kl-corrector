using System.Runtime.InteropServices;
using System.Text;

namespace LanguageSwitcher.Input;

internal static class KeyboardReplacementBuilder
{
    internal static List<InputSequenceStep> Create(
        string replacement, char? trailingCharacter, int charactersToDelete,
        nint layout, bool capsLock, KeyboardModifiers modifiersToNeutralize,
        int replacementCaretUnits = 0, bool restoreSoftLineBreak = false)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentOutOfRangeException.ThrowIfNegative(charactersToDelete);
        ArgumentOutOfRangeException.ThrowIfNegative(replacementCaretUnits);
        if (layout == 0) throw new ArgumentException("Keyboard layout is required.", nameof(layout));
        const KeyboardModifiers supported = KeyboardModifiers.Control | KeyboardModifiers.Alt | KeyboardModifiers.Shift;
        if ((modifiersToNeutralize & ~supported) != 0)
            throw new ArgumentOutOfRangeException(nameof(modifiersToNeutralize));
        // Scratch state belongs to this operation, never to another replacement/thread.
        var state = new byte[256];
        var translated = new StringBuilder(8);
        var text = new List<InputSequenceStep>();
        foreach (var character in replacement)
        {
            if (char.IsControl(character))
                throw new NotSupportedException("Control characters in replacement text require an explicit action.");
            AppendCharacter(text, character, layout, capsLock, state, translated);
        }
        if (trailingCharacter is { } trailing)
        {
            if (trailing is '\r' or '\n') Press(text, 0x0D);
            else if (trailing == '\t') Press(text, 0x09);
            else AppendCharacter(text, trailing, layout, capsLock, state, translated);
        }

        // Nothing destructive is built until every replacement character validates.
        var result = new List<InputSequenceStep>();
        var modifiers = InputInjector.GetModifierKeys(modifiersToNeutralize);
        for (var index = modifiers.Count - 1; index >= 0; index--)
            result.Add(new(InputSequenceAction.VirtualKeyUp, modifiers[index]));
        for (var index = 0; index < charactersToDelete; index++) Press(result, 0x08);
        result.AddRange(text);
        if (restoreSoftLineBreak)
        {
            result.Add(new(InputSequenceAction.VirtualKeyDown, 0x10));
            Press(result, 0x0D);
            result.Add(new(InputSequenceAction.VirtualKeyUp, 0x10));
        }
        if (replacementCaretUnits > 0)
        {
            result.Add(new(InputSequenceAction.VirtualKeyDown, 0x10));
            for (var index = 0; index < replacementCaretUnits; index++) Press(result, 0x25);
            result.Add(new(InputSequenceAction.VirtualKeyUp, 0x10));
        }
        return result;
    }

    private static void AppendCharacter(List<InputSequenceStep> sequence, char character, nint layout, bool capsLock,
        byte[] state, StringBuilder translated)
    {
        var mapping = VkKeyScanEx(character, layout);
        var modifiers = (mapping >> 8) & 0xff;
        if (mapping == -1 || (modifiers & ~1) != 0)
            throw new NotSupportedException($"Character U+{(int)character:X4} cannot be entered by a plain key in this layout.");
        var key = (ushort)(mapping & 0xff);
        var shift = (modifiers & 1) != 0;
        if (capsLock && char.IsLetter(character)) shift = !shift;
        Array.Clear(state);
        state[key] = 0x80;
        state[0x14] = capsLock ? (byte)1 : (byte)0;
        if (shift) state[0x10] = 0x80;
        translated.Clear();
        var count = ToUnicodeEx(key, MapVirtualKeyEx(key, 0, layout), state,
            translated, translated.Capacity, 4, layout);
        var deadKey = count < 0 && translated.Length > 0 && translated[0] == character;
        if ((!deadKey && count != 1) || translated.Length == 0 || translated[0] != character)
            throw new NotSupportedException($"Character U+{(int)character:X4} has no verified literal key sequence.");
        if (shift) sequence.Add(new(InputSequenceAction.VirtualKeyDown, 0x10));
        Press(sequence, key);
        if (shift) sequence.Add(new(InputSequenceAction.VirtualKeyUp, 0x10));
        if (deadKey) Press(sequence, 0x20);
    }

    private static void Press(List<InputSequenceStep> sequence, ushort key)
    {
        sequence.Add(new(InputSequenceAction.VirtualKeyDown, key));
        sequence.Add(new(InputSequenceAction.VirtualKeyUp, key));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "VkKeyScanExW")]
    private static extern short VkKeyScanEx(char character, nint layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ToUnicodeEx")]
    private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder result, int size, uint flags, nint layout);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyEx(uint key, uint type, nint layout);
}
