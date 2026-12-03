using BepInEx.Logging;
using Mono.Cecil;
using Mono.Cecil.Cil;
using RealismCommonLib.Schema;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RealismCommonLib.Prepatch
{
    // BepInEx preloader patcher (BepInEx\patchers): adds the Realism item stat fields from the shared schema to the
    // EFT template classes, so Newtonsoft fills them from _props like vanilla stats, plus the shared enum members.
    // Found by BepInEx through the static TargetDLLs + Patch members.
    public static class RealismFieldsPatcher
    {
        public static IEnumerable<string> TargetDLLs { get; } = new[] { "Assembly-CSharp.dll" };

        public static void Patch(AssemblyDefinition assembly)
        {
            ManualLogSource log = Logger.CreateLogSource("RealismCommonLib.Prepatch");
            ModuleDefinition module = assembly.MainModule;
            Dictionary<string, TypeDefinition> types = module.GetTypes().GroupBy(t => t.FullName).ToDictionary(g => g.Key, g => g.First());

            int added = 0;
            foreach (FieldSpec spec in ItemSchemas.ClientFields.GroupBy(f => (f.Target, f.WireName)).Select(g => g.First()))
            {
                string typeName = TargetTypeName(spec.Target);
                if (!types.TryGetValue(typeName, out TypeDefinition? target))
                {
                    log.LogError($"{typeName} not found; {spec.WireName} not added.");
                    continue;
                }

                // Newtonsoft matches _props keys to members ignoring case, so a near-duplicate name on the type, a base
                // or a subclass would steal the value (or break deserialisation if the types differ).
                string? clash = FindClash(target, types, spec.WireName!);
                if (clash != null)
                {
                    log.LogError($"{typeName}.{spec.WireName} not added: clashes with {clash}.");
                    continue;
                }

                var field = new FieldDefinition(spec.WireName, FieldAttributes.Public, FieldType(module, spec.Type));
                target.Fields.Add(field);
                added++;

                string defaultNote = "CLR default";
                if (!IsClrDefault(spec))
                {
                    int ctors = AddDefaultToConstructors(target, field, spec, log);
                    defaultNote = $"default {spec.Default} set in {ctors} constructor(s)";
                }
                log.LogInfo($"Added {typeName}.{spec.WireName} ({spec.Type}, {defaultNote}).");
            }

            log.LogInfo($"{added} Realism item stat field(s) added.");

            // Real EItemAttributeId members for inspect panel rows, so the ids never collide with vanilla and EFT's own
            // icon lookup works.
            AddEnumMembers(types, "EFT.InventoryLogic.EItemAttributeId", ItemAttributeIds.All.Select(m => (m.Name, (object)m.Value)), log);
            // Plate hitbox types for Plates Overhaul. Named members, so JSON by name, ToString and the armour zone list work.
            AddEnumMembers(types, "EArmorPlateCollider", ArmorPlateColliderTypes.All.Select(m => (m.Name, (object)m.Value)), log);
        }

        // Each value must already be the enum's underlying type (int, short, ...), or the constant is invalid IL.
        private static void AddEnumMembers(Dictionary<string, TypeDefinition> types, string enumName, IEnumerable<(string Name, object Value)> members, ManualLogSource log)
        {
            if (!types.TryGetValue(enumName, out TypeDefinition? type) || !type.IsEnum)
            {
                log.LogError($"{enumName} not found; no members added.");
                return;
            }

            foreach ((string name, object value) in members)
            {
                // Another patcher may have taken the name or the value; two names on one value would share it.
                FieldDefinition? clash = type.Fields.FirstOrDefault(f => f.Name == name || (f.HasConstant && Equals(f.Constant, value)));
                if (clash != null)
                {
                    log.LogError($"{enumName}.{name} = {value} not added: clashes with {clash.Name}.");
                    continue;
                }

                type.Fields.Add(new FieldDefinition(name, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, type)
                {
                    Constant = value
                });
                log.LogInfo($"Added {enumName}.{name} = {value}.");
            }
        }

        private static string TargetTypeName(TargetClass target) => target switch
        {
            TargetClass.ItemTemplate => "EFT.InventoryLogic.ItemTemplate",
            TargetClass.WeaponTemplate => "EFT.InventoryLogic.WeaponTemplate",
            TargetClass.ModTemplate => "EFT.InventoryLogic.ModTemplate",
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, null),
        };

        private static TypeReference FieldType(ModuleDefinition module, FieldValueType type) => type switch
        {
            FieldValueType.Bool => module.TypeSystem.Boolean,
            FieldValueType.Int => module.TypeSystem.Int32,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };

        private static bool IsClrDefault(FieldSpec spec) => spec.Type switch
        {
            FieldValueType.Bool => spec.Default is not true,
            FieldValueType.Int => spec.Default is null or 0,
            _ => false,
        };

        private static string? FindClash(TypeDefinition target, Dictionary<string, TypeDefinition> types, string name)
        {
            foreach (TypeDefinition t in Ancestors(target, types).Concat(Descendants(target, types)))
            {
                // Explicit interface implementations ("Iface.Member") aren't serialised, so skip them.
                IEnumerable<string> members = t.Fields.Select(f => f.Name).Concat(t.Properties.Select(p => p.Name)).Where(n => !n.Contains("."));
                string? hit = members.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return $"{t.FullName}.{hit}";
            }
            return null;
        }

        // The type itself and its base classes within Assembly-CSharp.
        private static IEnumerable<TypeDefinition> Ancestors(TypeDefinition type, Dictionary<string, TypeDefinition> types)
        {
            for (TypeDefinition? t = type; t != null; t = t.BaseType != null && types.TryGetValue(t.BaseType.FullName, out var b) ? b : null)
                yield return t;
        }

        private static IEnumerable<TypeDefinition> Descendants(TypeDefinition type, Dictionary<string, TypeDefinition> types) =>
            types.Values.Where(t => t != type && Ancestors(t, types).Contains(type));

        // Newtonsoft runs the constructor before filling fields from _props, so a default set here is only kept when
        // the item's _props doesn't have the key.
        private static int AddDefaultToConstructors(TypeDefinition type, FieldDefinition field, FieldSpec spec, ManualLogSource log)
        {
            int count = 0;
            foreach (MethodDefinition ctor in type.Methods.Where(m => m.IsConstructor && !m.IsStatic && m.HasBody))
            {
                if (ctor.Body.HasExceptionHandlers)
                {
                    log.LogError($"{type.FullName}::{ctor.Name}({ctor.Parameters.Count} params) has exception handlers; default for {field.Name} not set there.");
                    continue;
                }

                ILProcessor il = ctor.Body.GetILProcessor();
                foreach (Instruction ret in ctor.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
                {
                    Instruction first = il.Create(OpCodes.Ldarg_0);
                    il.InsertBefore(ret, first);
                    il.InsertBefore(ret, LoadDefault(il, spec));
                    il.InsertBefore(ret, il.Create(OpCodes.Stfld, field));

                    // Anything that jumped to the ret now has to run the default first.
                    foreach (Instruction i in ctor.Body.Instructions)
                    {
                        if (i.Operand == ret && i != first) i.Operand = first;
                        if (i.Operand is Instruction[] targets)
                            for (int t = 0; t < targets.Length; t++)
                                if (targets[t] == ret) targets[t] = first;
                    }
                }
                count++;
            }
            return count;
        }

        private static Instruction LoadDefault(ILProcessor il, FieldSpec spec) => spec.Type switch
        {
            FieldValueType.Bool => il.Create(spec.Default is true ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0),
            FieldValueType.Int => il.Create(OpCodes.Ldc_I4, (int)spec.Default!),
            _ => throw new ArgumentOutOfRangeException(nameof(spec), spec.Type, null),
        };
    }
}
