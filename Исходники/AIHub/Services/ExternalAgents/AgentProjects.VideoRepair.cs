using System.IO;
using AIHub.Services.VideoRepair;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private sealed class RepairDraft : Draft
    {
        internal const int PromptLimit = 8192;
        public required string Prompt { get; init; }
        public string Method { get; init; } = "model";
        public bool Lite { get; init; }
        public bool ControlNet { get; init; }
        public bool Expression { get; init; }
        public int Seed { get; init; }

        internal override object Create(Scenario scenario)
        {
            RequireText(Prompt, "prompt");
            if (Prompt.Length > PromptLimit)
                throw new InvalidDataException($"prompt may contain up to {PromptLimit} characters.");
            if (Seed < 0) throw new InvalidDataException("seed must be nonnegative.");
            if (Method is not ("model" or "detail" or "surface"))
                throw new InvalidDataException("method must be model, detail or surface.");
            if (Expression && Method != "detail")
                throw new InvalidDataException("expression requires method detail.");

            return SaveFile(scenario, VrpStore.Extension, path =>
            {
                using var store = VrpStore.Create(path);
                var project = store.Project;
                project.Title = Title;
                project.ExternalAgentProject = true;
                var layer = new VrpLayer
                {
                    Name = Title,
                    Edit = new VrpEdit { Prompt = Prompt, Method = Method, Lite = Lite,
                        ControlNet = ControlNet, Expression = Expression, Seed = Seed }
                };
                project.Layers.Add(layer);
                project.SelectedLayerId = layer.Id;
                store.Save();
            });
        }
    }
}
