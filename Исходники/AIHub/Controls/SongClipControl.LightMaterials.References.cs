using System.IO;
using System.Windows;
using AIHub.Controls.Characters;
using AIHub.Services;
using AIHub.Services.Characters;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private string CardName(LightCard card) => string.IsNullOrWhiteSpace(card.Name)
        ? card.Category == "performer" ? MT("Character") : MT("Category." + card.Category)
        : card.Name;

    private UIElement MaterialPhoto(string? file, double height)
    {
        if (file == null) return LightText("◇", 26);
        try
        {
            using var stream = File.OpenRead(_store.Resolve(_project.Id, file));
            return new W.Image { Height = height, Margin = new(3),
                Stretch = System.Windows.Media.Stretch.Uniform, Source = MaterialBitmap(stream, height < 100 ? 160 : 480) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileFormatException
            or NotSupportedException or System.Runtime.InteropServices.COMException or ArgumentException)
        { return LightText(MT("BrokenPhoto"), 14); }
    }

    private UIElement PhotoEditor(LightCard card)
    {
        var strip = new W.WrapPanel();
        foreach (var file in card.Files)
        {
            var remove = LightButton("×", () =>
            {
                card.Files = card.Files.Where(x => x != file).ToArray();
                card.Description = "";
                UpdateLightReferences(); LightChanged(); LightRefresh();
            }, "Materials.DropPhoto." + card.Id);
            remove.ToolTip = MT("RemovePhoto");
            var replace = MB("ReplacePhoto", () => _ = AttachLightPhotosAsync(card, false, file));
            var cell = MS(MaterialPhoto(file, 64), MW(remove, replace));
            strip.Children.Add(cell);
        }
        var body = MS();
        if (card.Files.Length != 0)
        {
            body.Children.Add(MaterialPhoto(card.Files[0], card.Category == "performer" ? 140 : 190));
            body.Children.Add(strip);
        }
        var actions = MW(MB(card.Files.Length == 0 ? "FromFiles" : "AddPhoto", () => _ = AttachLightPhotosAsync(card)));
        if (card.Category is "performer" or "character") actions.Children.Add(MB("FromDB", () => _ = AttachLightPhotosAsync(card, true)));
        body.Children.Add(actions);
        return body;
    }

    private async Task AttachLightPhotosAsync(LightCard card, bool fromLibrary = false, string? replace = null, LightLayer? layer = null)
    {
        if (_materialImport) return;
        _materialImport = true;
        var project = _project;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var existing = SongClipReferences.For(project);
            var proposed = new List<SongClipReference>();
            string? characterName = null;
            if (fromLibrary)
            {
                var choice = CharacterPickerWindow.Pick(Window.GetWindow(this), _l, id => existing
                    .Where(x => x.CharacterId == id).Select(x => x.CharacterImageId).ToArray());
                if (choice == null) return;
                characterName = choice.Card.Performer.Name;
                var all = await CharacterProjectImports.SongClipAsync(_store, project, choice, true, _l, token);
                proposed.AddRange(all.Where(x => existing.All(r => r.File != x.File)));
            }
            else
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                    { Title = MT("FromFiles"), Filter = MT("Pictures") + "|*.png;*.jpg;*.jpeg;*.webp",
                        CheckFileExists = true, Multiselect = replace == null && layer == null };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                foreach (var file in dialog.FileNames)
                {
                    var relative = await _store.ImportAsync(project.Id, file, token);
                    proposed.Add(new(relative, "object", ""));
                }
            }
            if (_project != project || project.LightPro == null || !Mat.Cards.Contains(card)) return;
            var added = new List<SongClipReference>();
            string? duplicate = null;
            foreach (var candidate in proposed.DistinctBy(x => x.File, StringComparer.OrdinalIgnoreCase))
            {
                if (Mat.Cards.FirstOrDefault(c => c.AllFiles.Contains(candidate.File, StringComparer.OrdinalIgnoreCase)) is { } current)
                {
                    duplicate = CardName(current);
                    continue;
                }
                added.Add(candidate);
            }
            if (added.Count > 0 && layer != null)
            {
                if (card.Layers?.Contains(layer) != true) return;
                layer.File = added[0].File;
                layer.Description = "";
                UpdateLightReferences(); LightChanged(); LightRefresh(); Checkpoint();
            }
            else if (added.Count > 0)
            {
                var files = card.Files.ToList();
                if (replace != null && files.IndexOf(replace) is >= 0 and var index) files[index] = added[0].File;
                else files.AddRange(added.Select(x => x.File));
                card.Files = files.ToArray();
                card.Description = "";
                if (string.IsNullOrWhiteSpace(card.Name) && !string.IsNullOrWhiteSpace(characterName)) card.Name = characterName;
                if (fromLibrary && string.IsNullOrWhiteSpace(card.Role)) card.Role = added[0].Description;
                UpdateLightReferences(added); LightChanged(); LightRefresh(); Checkpoint();
            }
            if (duplicate != null) LightNotice(MT("PhotoBusy", duplicate));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { LightNotice(FormatEngineProgress(error.Message)); }
        finally { _materialImport = false; }
    }

    private void UpdateLightReferences(IEnumerable<SongClipReference>? added = null)
    {
        var previous = SongClipReferences.For(_project).Concat(added ?? []).ToDictionary(r => r.File, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<SongClipReference>();
        foreach (var card in Mat.Cards)
        {
            string category = card.Category switch
            {
                "performer" => card.Parts.Length > 0 ? "performer" : "support",
                "character" => "support",
                "crowd" or "creature" => card.Category,
                "world" or "location" or "interior" or "building" => "world",
                "costume" or "makeup" or "accessory" => "appearance",
                "style" or "palette" or "light" or "weather" or "mood" => "style",
                "composition" or "camera" or "motion" => "staging",
                _ => "object"
            };
            foreach (var file in card.Files)
            {
                var old = previous.GetValueOrDefault(file);
                var direction = new SongClipDirectionCard
                {
                    EntityId = card.Id, Name = card.Name, Category = category,
                    Role = category == "performer" ? "leadVocal" : "none", Rules = card.Keep, Appearances = card.Target
                };
                var notes = string.Join(" · ", new[] { CardName(card), card.Role, card.Target, card.Keep }.Where(x => !string.IsNullOrWhiteSpace(x)));
                var entry = SongClipDirectionReference.Create(file, notes, direction) with
                    { CharacterId = old?.CharacterId, CharacterImageId = old?.CharacterImageId };
                if (old?.Direction?.Reading is { } reading && SongClipDirectionReference.InputKey(entry, reading.SourceHash) == reading.InputKey)
                    entry = entry with { Direction = entry.Direction! with { Reading = reading } };
                ordered.Add(entry);
            }
        }
        // Keep the original subject numbers stable when a wardrobe photo is added.
        foreach (var card in Mat.Cards)
        foreach (var layer in card.Wardrobe.Where(x => x.File.Length != 0))
        {
            var name = CardName(card) + " · " + (layer.Name.Length == 0 ? MT("Layers") : layer.Name);
            var entry = SongClipDirectionReference.Create(layer.File, name, new()
            {
                EntityId = layer.Id, Name = name, Category = "appearance", Rules = layer.Notes
            });
            if (previous.GetValueOrDefault(layer.File)?.Direction?.Reading is { } reading &&
                SongClipDirectionReference.InputKey(entry, reading.SourceHash) == reading.InputKey)
                entry = entry with { Direction = entry.Direction! with { Reading = reading } };
            ordered.Add(entry);
        }
        _project.References = ordered.ToArray();
        _project.Reference = ordered.FirstOrDefault()?.File ?? "";
    }

    private bool FinishCard(LightCard card)
    {
        if (card.Empty)
        {
            LightNotice(MT(card.Category == "performer" ? "EmptyPerson" : "EmptyObject"));
            return false;
        }
        if (card.Events.Any(x => string.IsNullOrWhiteSpace(x.Action)
            || (x.Start != null || x.End != null) && !(x.Start >= 0 && x.End > x.Start && x.End <= Mat.Duration)))
        { LightNotice(MT("NeedEvent")); return false; }
        UpdateLightReferences();
        return true;
    }

    private void RemoveCard(LightCard card)
    {
        if (!card.Empty && !MaterialDialog(MT("DeleteCard", CardName(card)), LightText(MT("DeleteNote")))) return;
        Mat.Cards.Remove(card);
        if (_lightPerson == card) _lightPerson = null;
        if (_lightObject == card) _lightObject = null;
        UpdateLightReferences(); LightChanged(); LightRefresh();
    }
}
