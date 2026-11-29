// Offline check of SoM's skill-scaled sneak speed rewrite (Patches/P_Character_UpdateWalking.cs) against the real
// Character.UpdateWalking, alone and together with SNEAKer and ThunderFeet in every order. Run: ./run.sh
// Nothing is launched: the game's method is read and rewritten as a list of instructions in a plain Mono process, never run.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

internal static class Check
{
    private static int pass, fail, notAssessed;

    private static void Result(bool ok, string name, string detail)
    {
        if (ok) pass++; else fail++;
        System.Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}: {detail}");
    }

    private static void NotAssessed(string name, string why)
    {
        notAssessed++;
        System.Console.WriteLine($"NOT ASSESSED  {name}: {why}");
    }

    private static int Main(string[] args)
    {
        Assembly som = Assembly.LoadFrom(args[0]);
        string sneakerPath = args.Length > 1 && args[1] != "-" ? args[1] : null;
        string thunderPath = args.Length > 2 && args[2] != "-" ? args[2] : null;

        Type sneak = som.GetType("ShadowsOfMidgard.SneakSpeed", true);
        MethodInfo somAttach = sneak.GetMethod("Attach", BindingFlags.Static | BindingFlags.Public);
        MethodInfo somApply = sneak.GetMethod("Apply", BindingFlags.Static | BindingFlags.Public);
        MethodInfo walking = AccessTools.Method(typeof(Character), "UpdateWalking");
        FieldInfo crouch = AccessTools.Field(typeof(Character), "m_crouchSpeed");
        FieldInfo jog = AccessTools.Field(typeof(Character), "m_speed");

        List<CodeInstruction> Original() => PatchProcessor.GetOriginalInstructions(walking, out ILGenerator _);

        Func<List<CodeInstruction>, bool> Som = code =>
        {
            object[] a = { code, null };
            bool ok = (bool)somAttach.Invoke(null, a);
            if (!ok) System.Console.WriteLine($"      SoM refused: {a[1]}");
            return ok;
        };

        Func<List<CodeInstruction>, bool> Sneaker = null;
        MethodInfo sneakerHook = null;
        if (sneakerPath != null && System.IO.File.Exists(sneakerPath))
        {
            Type patch = Assembly.LoadFrom(sneakerPath).GetType("SNEAKer.Plugin+UpdateWalingPatch", true);
            MethodInfo tr = patch.GetMethod("Transpiler", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            sneakerHook = patch.GetMethod("GetMoveSpeed", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Sneaker = code =>
            {
                var outp = ((IEnumerable<CodeInstruction>)tr.Invoke(null, new object[] { code.ToList() })).ToList();
                code.Clear(); code.AddRange(outp);
                return code.Count(c => c.Calls(sneakerHook)) == 1;
            };
        }

        Func<List<CodeInstruction>, bool> Thunder = null;
        MethodInfo thunderSneak = null;
        if (thunderPath != null && System.IO.File.Exists(thunderPath))
        {
            Type tf = Assembly.LoadFrom(thunderPath).GetType("ThunderFeet.WalkingSpeed", true);
            MethodInfo att = tf.GetMethod("Attach", BindingFlags.Static | BindingFlags.NonPublic);
            thunderSneak = tf.GetMethod("Sneak", BindingFlags.Static | BindingFlags.Public);
            Thunder = code =>
            {
                object[] a = { code, null };
                bool ok = (bool)att.Invoke(null, a);
                if (!ok) System.Console.WriteLine($"      ThunderFeet refused: {a[1]}");
                return ok;
            };
        }

        // SoM's call must be: ldarg.0; call Apply; stloc <the speed local>, inside the sneak branch, and the value under it
        // must come from the sneak load (vanilla's ldfld m_crouchSpeed, SNEAKer's call, or ThunderFeet's Sneak on top).
        string Placement(List<CodeInstruction> code)
        {
            var at = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(somApply)).ToList();
            if (at.Count != 1) return $"{at.Count} SoM calls, expected 1";
            int i0 = at[0];
            if (code[i0 - 1].opcode != OpCodes.Ldarg_0) return "no ldarg.0 before the SoM call";
            // Another adding mod (ThunderFeet) patched after SoM puts its own "ldarg.0; call" between SoM's call and the
            // store. Both only add to the value, so the order does not change the result; step over it.
            int st = i0 + 1;
            while (st + 1 < code.Count && code[st].opcode == OpCodes.Ldarg_0 && thunderSneak != null && code[st + 1].Calls(thunderSneak))
                st += 2;
            if (!code[st].IsStloc()) return "the SoM call is not followed by the speed store";
            int js = code.FindIndex(code.FindIndex(c => c.LoadsField(jog)), c => c.IsStloc());
            if (code[js].opcode != code[st].opcode || !Equals(code[js].operand, code[st].operand))
                return "the SoM call stores into a different local from the jog speed";
            // Walk back over other mods' "ldarg.0; call" pairs to the value itself.
            int v = i0 - 2;
            while (v > 1 && code[v].opcode == OpCodes.Call && code[v - 1].opcode == OpCodes.Ldarg_0 &&
                   (thunderSneak != null && code[v].Calls(thunderSneak)))
                v -= 2;
            bool fromSneakLoad = code[v].LoadsField(crouch) || (sneakerHook != null && code[v].Calls(sneakerHook));
            return fromSneakLoad ? null : $"the value under the SoM call is '{code[v]}', not the sneak load";
        }

        void Case(string name, params (string who, Func<List<CodeInstruction>, bool> step)[] steps)
        {
            if (steps.Any(s => s.step == null))
            {
                NotAssessed(name, string.Join(", ", steps.Where(s => s.step == null).Select(s => s.who)) + " DLL not given");
                return;
            }
            var code = Original();
            var refused = steps.Where(s => !s.step(code)).Select(s => s.who).ToList();
            string bad = refused.Count > 0 ? "refused by " + string.Join(", ", refused) : Placement(code);
            int extra = code.Count - Original().Count;
            Result(bad == null, name, bad ?? $"placed before the sneak store; {extra} instructions added");
        }

        Case("vanilla UpdateWalking", ("SoM", Som));
        Case("SNEAKer then SoM", ("SNEAKer", Sneaker), ("SoM", Som));
        Case("SoM then SNEAKer", ("SoM", Som), ("SNEAKer", Sneaker));
        Case("ThunderFeet then SoM", ("ThunderFeet", Thunder), ("SoM", Som));
        Case("SoM then ThunderFeet", ("SoM", Som), ("ThunderFeet", Thunder));
        Case("SNEAKer, ThunderFeet, SoM", ("SNEAKer", Sneaker), ("ThunderFeet", Thunder), ("SoM", Som));
        Case("SoM, SNEAKer, ThunderFeet", ("SoM", Som), ("SNEAKer", Sneaker), ("ThunderFeet", Thunder));
        Case("ThunderFeet, SoM, SNEAKer", ("ThunderFeet", Thunder), ("SoM", Som), ("SNEAKer", Sneaker));

        // Control: a method without the IsEncumbered test must be left exactly as it was.
        {
            var code = Original();
            MethodInfo enc = AccessTools.Method(typeof(Character), "IsEncumbered");
            foreach (var c in code.Where(c => c.Calls(enc))) { c.opcode = OpCodes.Ldc_I4_0; c.operand = null; }
            var copy = code.ToList();
            bool ok = (bool)somAttach.Invoke(null, new object[] { code, null });
            Result(!ok && code.SequenceEqual(copy), "control: IsEncumbered test missing", ok ? "it patched anyway" : "left untouched");
        }

        NotAssessed("bonus at run time (local player, skill factor, encumbered, SNEAKer step-aside)",
            "needs a live Player; an in-game check is owed");

        System.Console.WriteLine($"VERDICT:{(fail > 0 ? "FAIL" : notAssessed > 0 ? "NOT ASSESSED" : "PASS")}  " +
                          $"({pass} pass, {fail} fail, {notAssessed} not assessed of {pass + fail + notAssessed})");
        return fail > 0 ? 1 : notAssessed > 0 ? 4 : 0;
    }
}
