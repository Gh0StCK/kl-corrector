using System.Diagnostics;
using System.Runtime.InteropServices;
using LanguageSwitcher.Input;
using LanguageSwitcher.Layout;

namespace LanguageSwitcher.Tests;

internal static class KeyboardReplacementTests
{
    internal static void BoundsPreparationAllocations()
    {
        var layout = KeyboardLayoutService.GetLoadedLayouts().FirstOrDefault(candidate =>
            KeyboardLayoutService.GetLanguageFromLayout(candidate) == KeyboardLanguage.Latin);
        if (layout == 0)
        {
            Console.WriteLine("  SKIP preparation allocation check: no Latin layout is loaded.");
            return;
        }
        var allocationsBounded = true;
        foreach (var length in new[] { 6, 12, 128 })
        {
            var token = new string('a', length);
            const int iterations = 200;
            for (var warmup = 0; warmup < 20; warmup++)
                KeyboardReplacementBuilder.Create(token, ' ', 7, layout, false, KeyboardModifiers.None);
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var startedAt = Stopwatch.GetTimestamp();
            for (var index = 0; index < iterations; index++)
            {
                var sequence = KeyboardReplacementBuilder.Create(token, ' ', 7, layout, false, KeyboardModifiers.None);
                Require(sequence.Count == 2 * (length + 1 + 7), "Preparation lost a key stroke.");
                GC.KeepAlive(sequence);
            }
            var elapsed = Stopwatch.GetElapsedTime(startedAt).TotalMicroseconds / iterations;
            var bytes = (GC.GetAllocatedBytesForCurrentThread() - allocatedBefore) / iterations;
            Console.WriteLine($"  Preparation length={length}: {bytes} B/op; {elapsed:F2} us/op (not field latency)");
            allocationsBounded &= bytes <= 4096 + 96 * length;
        }
        Require(allocationsBounded, "Preparation allocates character-sized scratch buffers for every letter.");
    }

    internal static void PreservesIndependentKeyBatches()
    {
        var layout = KeyboardLayoutService.GetLoadedLayouts().FirstOrDefault(candidate =>
            KeyboardLayoutService.GetLanguageFromLayout(candidate) == KeyboardLanguage.Latin);
        if (layout == 0)
        {
            Console.WriteLine("  SKIP key batch fixture: no Latin layout is loaded.");
            return;
        }
        InputSequenceStep[] expected =
        [
            new(InputSequenceAction.VirtualKeyDown, 0x41), new(InputSequenceAction.VirtualKeyUp, 0x41),
            new(InputSequenceAction.VirtualKeyDown, 0x10), new(InputSequenceAction.VirtualKeyDown, 0x41),
            new(InputSequenceAction.VirtualKeyUp, 0x41), new(InputSequenceAction.VirtualKeyUp, 0x10),
            new(InputSequenceAction.VirtualKeyDown, 0x31), new(InputSequenceAction.VirtualKeyUp, 0x31),
            new(InputSequenceAction.VirtualKeyDown, 0x41), new(InputSequenceAction.VirtualKeyUp, 0x41),
            new(InputSequenceAction.VirtualKeyDown, 0x20), new(InputSequenceAction.VirtualKeyUp, 0x20)
        ];
        Parallel.For(0, 200, _ =>
        {
            var actual = KeyboardReplacementBuilder.Create("aA1a", ' ', 0, layout, false, KeyboardModifiers.None);
            Require(actual.SequenceEqual(expected), "Key batches lost character state or shared scratch buffers across operations.");
        });
    }

    internal static void Matrix()
    {
        var layouts = new nint[GetKeyboardLayoutList(0, null)];
        GetKeyboardLayoutList(layouts.Length, layouts);
        var ru = layouts.FirstOrDefault(layout => KeyboardLayoutService.GetLanguageFromLayout(layout) == KeyboardLanguage.Russian);
        var latin = layouts.FirstOrDefault(layout => KeyboardLayoutService.GetLanguageFromLayout(layout) == KeyboardLanguage.Latin);
        if (ru == 0 || latin == 0)
        {
            Console.WriteLine("  SKIP native mapping matrix: requires already loaded Russian and Latin layouts; no layouts loaded by the test.");
            return;
        }
        foreach (var caps in new[] { false, true })
            foreach (var (text, layout) in new[] { ("привет", ru), ("ПРИВЕТ", ru), ("вытянутых", ru), ("Hello, World!", latin) })
            {
                var sequence = KeyboardReplacementBuilder.Create(text, ' ', 7, layout, caps, KeyboardModifiers.Shift);
                Require(sequence[0] == new InputSequenceStep(InputSequenceAction.VirtualKeyUp, 0x10), "Held Shift was not neutralized.");
                Require(sequence.Count(step => step == new InputSequenceStep(InputSequenceAction.VirtualKeyDown, 0x08)) == 7, "Incorrect deletion prefix.");
                Require(!sequence.Any(step => step.Action == InputSequenceAction.VirtualKeyDown && step.Value is 0x11 or 0x12),
                    "Typing unexpectedly requires Ctrl/Alt shortcuts.");
                var down = new HashSet<ushort> { 0x10 };
                foreach (var step in sequence)
                {
                    if (step.Action == InputSequenceAction.VirtualKeyDown) down.Add(step.Value);
                    else down.Remove(step.Value);
                }
                Require(down.Count == 0, "A modifier/key remains held.");
            }
        foreach (var invalid in new[] { "hello🙂", "a\nb", "a\tb", "helloЖ" })
        {
            try
            {
                KeyboardReplacementBuilder.Create(invalid, null, 8, latin, false, KeyboardModifiers.None);
                throw new InvalidOperationException("Unsupported input was accepted.");
            }
            catch (NotSupportedException) { }
        }
        var soft = KeyboardReplacementBuilder.Create("привет", null, 8, ru, false, KeyboardModifiers.None, restoreSoftLineBreak: true);
        Require(soft.TakeLast(4).SequenceEqual(new[]
        {
            new InputSequenceStep(InputSequenceAction.VirtualKeyDown, 0x10),
            new InputSequenceStep(InputSequenceAction.VirtualKeyDown, 0x0D),
            new InputSequenceStep(InputSequenceAction.VirtualKeyUp, 0x0D),
            new InputSequenceStep(InputSequenceAction.VirtualKeyUp, 0x10)
        }), "Soft line break was not restored explicitly.");
        var selection = KeyboardReplacementBuilder.Create("hello", null, 0, latin, false, KeyboardModifiers.None, replacementCaretUnits: 5);
        Require(selection.Count(step => step == new InputSequenceStep(InputSequenceAction.VirtualKeyDown, 0x25)) == 5, "Selection length was lost.");
        var polish = layouts.FirstOrDefault(layout => ((long)layout & 0xffff) == 0x0415);
        if (polish != 0)
        {
            var literal = KeyboardReplacementBuilder.Create("~", null, 0, polish, false, KeyboardModifiers.None);
            Require(literal.TakeLast(2).SequenceEqual(new[]
            {
                new InputSequenceStep(InputSequenceAction.VirtualKeyDown, 0x20),
                new InputSequenceStep(InputSequenceAction.VirtualKeyUp, 0x20)
            }), "Dead-key literal lacks its neutral space stroke.");
        }
    }

#if EXPERIMENTAL_DIRECT_INPUT
    internal static void RejectsChangedLayoutBeforeDeletion()
    {
        var layout = KeyboardLayoutService.GetLoadedLayouts().FirstOrDefault();
        Require(layout != 0, "No keyboard layout is available.");
        var checks = 0;
        var reads = 0;
        var injector = new InputInjector
        {
            ResolveKeyboardLayout = () => layout,
            ActivateKeyboardLayout = _ => { },
            ReadCurrentKeyboardLayout = () => { reads++; return 0; },
            // Safety tripwire: the unfixed version must not emit any input either.
            CanCommitReplacement = () => ++checks <= 2
        };
        try
        {
            injector.ReplaceText(1, " ", null);
            throw new InvalidOperationException("A changed layout was accepted.");
        }
        catch (InputSupersededException) { }
        Require(reads > 0, "Active keyboard layout was never checked before the destructive batch.");
    }

    internal static void CancelsLayoutActivationBeforePosting()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var target = new Form();
                var calls = 0;
                try
                {
                    new KeyboardLayoutService().RequestLoadedLayout(target.Handle,
                        GetKeyboardLayout(0), () => { calls++; return false; });
                    throw new InvalidOperationException("Cancelled activation was accepted.");
                }
                catch (InputSupersededException) { }
                Require(calls == 1, "Cancellation was not checked before posting the layout request.");
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }
#endif

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] nint[]? layouts);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
}
