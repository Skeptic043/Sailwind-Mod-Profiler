using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SailwindModProfiler
{
    internal static class SailRegistration
    {
        // A registrar directly assigns a retained prefab to the game's array. Match that write,
        // rather than attributing a prefab just because a plugin can read it or uses a similar name.
        internal static IEnumerable<KeyValuePair<int, FieldInfo>> DirectPrefabs(MethodInfo registrar, FieldInfo registry,
            Type prefab)
        {
            CodeInstruction[] code = PatchProcessor.GetOriginalInstructions(registrar)
                .Where(instruction => instruction.opcode != OpCodes.Nop).ToArray();
            for (int i = 0; i + 3 < code.Length; i++)
            {
                if (code[i].opcode == OpCodes.Ldfld && Equals(code[i].operand, registry) &&
                    TryReadIndex(code[i + 1], out int index) &&
                    code[i + 2].opcode == OpCodes.Ldsfld && code[i + 2].operand is FieldInfo field &&
                    field.FieldType == prefab && field.DeclaringType.Assembly == registrar.DeclaringType.Assembly &&
                    code[i + 3].opcode == OpCodes.Stelem_Ref)
                    yield return new KeyValuePair<int, FieldInfo>(index, field);
            }
        }

        private static bool TryReadIndex(CodeInstruction instruction, out int index)
        {
            OpCode code = instruction.opcode;
            if (code == OpCodes.Ldc_I4 || code == OpCodes.Ldc_I4_S)
                index = Convert.ToInt32(instruction.operand);
            else if (code.Value >= OpCodes.Ldc_I4_0.Value && code.Value <= OpCodes.Ldc_I4_8.Value)
                index = code.Value - OpCodes.Ldc_I4_0.Value;
            else
                index = -1;
            return index >= 0;
        }
    }
}
