using System.Globalization;

namespace AgencyHub.Modules.Automation.Application;

internal enum InstructionKind
{
    /// <summary>Run one catalog step (business action, wait or approval).</summary>
    Step = 1,

    /// <summary>Evaluate a branch's conditions: continue with the "Evet" path or jump to the "Hayır" path.</summary>
    Branch = 2,

    /// <summary>End of an "Evet" path: jump over the "Hayır" path.</summary>
    Jump = 3,
}

/// <param name="Kind">What the engine does.</param>
/// <param name="Action">The step (Step and Branch).</param>
/// <param name="Target">Branch: first instruction of the "Hayır" path; Jump: instruction after the branch.</param>
/// <param name="Path">Turkish position shown in the run history, e.g. "3" or "3 › Evet 1".</param>
/// <param name="Depth">0 for the main list, 1 inside a branch path.</param>
internal sealed record Instruction(InstructionKind Kind, ActionDefinition? Action, int Target, string Path, int Depth);

/// <summary>
/// Flattens a definition into a linear program with jumps. A paused run stores only the index of its next
/// instruction; published versions are immutable, so the same version always compiles to the same program.
/// </summary>
internal static class WorkflowProgram
{
    public static IReadOnlyList<Instruction> Compile(IReadOnlyList<ActionDefinition> actions)
    {
        var program = new List<Instruction>();
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            var path = Number(i);
            if (action.Type != AutomationCatalog.BranchAction)
            {
                program.Add(new Instruction(InstructionKind.Step, action, -1, path, 0));
                continue;
            }

            var branchIndex = program.Count;
            program.Add(new Instruction(InstructionKind.Branch, action, -1, path, 0));
            AddPath(program, action.Then, $"{path} › Evet");
            var jumpIndex = program.Count;
            program.Add(new Instruction(InstructionKind.Jump, null, -1, path, 1));
            program[branchIndex] = program[branchIndex] with { Target = program.Count };
            AddPath(program, action.Else, $"{path} › Hayır");
            program[jumpIndex] = program[jumpIndex] with { Target = program.Count };
        }

        return program;
    }

    private static void AddPath(List<Instruction> program, IReadOnlyList<ActionDefinition>? steps, string prefix)
    {
        var list = steps ?? [];
        for (var j = 0; j < list.Count; j++)
        {
            program.Add(new Instruction(InstructionKind.Step, list[j], -1, $"{prefix} {Number(j)}", 1));
        }
    }

    private static string Number(int index) => (index + 1).ToString(CultureInfo.InvariantCulture);
}
