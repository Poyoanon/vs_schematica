using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Schematica.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Schematica.GUI
{
    public class SchematicaInfoDialog : GuiDialog
    {
        private const int RowsPerPage = 12;

        private BlockSchematicStructure? schematic;
        private BlockCounterRow[] rows = Array.Empty<BlockCounterRow>();
        private int currentPage;

        public override string? ToggleKeyCombinationCode => null;

        public SchematicaInfoDialog(ICoreClientAPI capi) : base(capi)
        {
        }

        public void SetSchematic(BlockSchematicStructure schematic)
        {
            this.schematic = schematic ?? throw new ArgumentNullException(nameof(schematic));
            try
            {
                rows = BuildRows(schematic);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                capi.Logger.Error("[Rustmatica] Failed to build block counter: {0}", ex);
                rows = Array.Empty<BlockCounterRow>();
            }

            currentPage = 0;
        }

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            SetupDialog();
        }

        private void SetupDialog()
        {
            var dialogBounds = ElementBounds
                .Fixed(0, 0, 540, 500)
                .WithAlignment(EnumDialogArea.CenterMiddle);
            var bgBounds = ElementBounds.Fixed(0, 0, 540, 500);

            try
            {
                SingleComposer = capi.Gui.CreateCompo("schematicaplusblockcounter", dialogBounds)
                    .AddShadedDialogBG(bgBounds)
                    .AddDialogTitleBar(Lang.Get("schematicaplus:gui-block-counter-title"), OnTitleBarCloseClicked)
                    .BeginChildElements(bgBounds)
                    .AddRichtext(BuildSummaryText(), CairoFont.WhiteDetailText(), ElementBounds.Fixed(20, 48, 460, 40), "counterSummary")
                    .AddStaticText(Lang.Get("schematicaplus:gui-material"), CairoFont.WhiteDetailText(), ElementBounds.Fixed(20, 96, 370, 22))
                    .AddStaticText(Lang.Get("schematicaplus:gui-count"), CairoFont.WhiteDetailText(), ElementBounds.Fixed(420, 96, 100, 22))
                    .AddRichtext(BuildMaterialPageText(), CairoFont.WhiteDetailText(), ElementBounds.Fixed(20, 124, 370, 230), "counterMaterials")
                    .AddRichtext(BuildCountPageText(), CairoFont.WhiteDetailText(), ElementBounds.Fixed(420, 124, 100, 230), "counterCounts")
                    .AddSmallButton(Lang.Get("schematicaplus:gui-previous"), OnPreviousPageClick, ElementBounds.Fixed(20, 370, 110, 30))
                    .AddDynamicText(BuildPageLabel(), CairoFont.WhiteDetailText(), ElementBounds.Fixed(190, 376, 160, 20), "counterPage")
                    .AddSmallButton(Lang.Get("schematicaplus:gui-next"), OnNextPageClick, ElementBounds.Fixed(410, 370, 110, 30))
                    .AddSmallButton(Lang.Get("schematicaplus:gui-close"), OnCloseClick, ElementBounds.Fixed(220, 430, 100, 30))
                    .EndChildElements()
                    .Compose();
            }
            catch (InvalidOperationException ex)
            {
                capi.Logger.Error("[Rustmatica] Error creating block counter dialog: {0}", ex);
                TryClose();
            }
        }

        private BlockCounterRow[] BuildRows(BlockSchematicStructure loadedSchematic)
        {
            var materialCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var blockData in loadedSchematic.Blocks)
            {
                if (!TryAddChiseledMaterialCounts(materialCounts, blockData)
                    && !string.IsNullOrWhiteSpace(blockData.BlockCode))
                {
                    AddCount(materialCounts, blockData.BlockCode, 1);
                }
            }

            return materialCounts
                .OrderByDescending(entry => entry.Value)
                .ThenBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new BlockCounterRow(GetBlockName(entry.Key), entry.Value))
                .ToArray();
        }

        private bool TryAddChiseledMaterialCounts(Dictionary<string, int> materialCounts, SerializableBlock blockData)
        {
            if (blockData.BlockEntityData.IsEmpty
                || string.IsNullOrWhiteSpace(blockData.BlockCode)
                || blockData.BlockCode.IndexOf("chiseled", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            try
            {
                string ascii85Data = Encoding.UTF8.GetString(blockData.BlockEntityData.ToArray());
                byte[] decodedData = Ascii85.Decode(ascii85Data);
                var tree = new TreeAttribute();
                using var stream = new MemoryStream(decodedData);
                using var reader = new BinaryReader(stream);
                tree.FromBytes(reader);

                string[] materialCodes = GetChiseledMaterialCodes(tree);
                if (materialCodes.Length == 0)
                {
                    return false;
                }

                foreach (string materialCode in materialCodes.Distinct(StringComparer.Ordinal))
                {
                    if (!string.IsNullOrWhiteSpace(materialCode) && !string.Equals(materialCode, "game:air", StringComparison.Ordinal))
                    {
                        AddCount(materialCounts, materialCode, 1);
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                capi.Logger.Warning("[Rustmatica] Failed to count chiseled block materials for {0}: {1}", blockData.BlockCode, ex.Message);
                return false;
            }
        }

        private string[] GetChiseledMaterialCodes(TreeAttribute tree)
        {
            var materialCodesAttribute = tree["materialCodes"] as StringArrayAttribute;
            if (materialCodesAttribute?.value is { Length: > 0 })
            {
                return materialCodesAttribute.value;
            }

            int[] materialIds = BlockEntityMicroBlock.MaterialIdsFromAttributes(tree, capi.World);
            return materialIds
                .Select(id => capi.World.GetBlock(id)?.Code?.ToString() ?? Lang.Get("schematicaplus:gui-unknown"))
                .ToArray();
        }

        private static string GetBlockName(string blockCode)
        {
            if (string.IsNullOrWhiteSpace(blockCode))
            {
                return Lang.Get("schematicaplus:gui-unknown");
            }

            string cleanCode = blockCode.Replace("game:", string.Empty, StringComparison.Ordinal)
                .Replace("-", " ", StringComparison.Ordinal)
                .Replace("_", " ", StringComparison.Ordinal);
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(cleanCode);
        }

        private string BuildSummaryText()
        {
            if (schematic == null)
            {
                return Lang.Get("schematicaplus:gui-no-schematic-data");
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}: {1}    {2}: {3}",
                Lang.Get("schematicaplus:gui-total-blocks"),
                schematic.TotalBlocks,
                Lang.Get("schematicaplus:gui-unique-block-types"),
                rows.Length);
        }

        private string BuildMaterialPageText()
        {
            if (rows.Length == 0)
            {
                return Lang.Get("schematicaplus:gui-no-block-info");
            }

            int firstRow = currentPage * RowsPerPage;
            int lastRow = Math.Min(firstRow + RowsPerPage, rows.Length);
            var text = new StringBuilder();
            for (int rowIndex = firstRow; rowIndex < lastRow; rowIndex++)
            {
                text.AppendLine(rows[rowIndex].Name);
            }

            return text.ToString();
        }

        private string BuildCountPageText()
        {
            if (rows.Length == 0)
            {
                return string.Empty;
            }

            int firstRow = currentPage * RowsPerPage;
            int lastRow = Math.Min(firstRow + RowsPerPage, rows.Length);
            var text = new StringBuilder();
            for (int rowIndex = firstRow; rowIndex < lastRow; rowIndex++)
            {
                text.AppendLine(rows[rowIndex].Count.ToString("N0", CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        private string BuildPageLabel()
        {
            int pageCount = Math.Max(1, (int)Math.Ceiling(rows.Length / (double)RowsPerPage));
            return Lang.Get("schematicaplus:gui-counter-page", currentPage + 1, pageCount);
        }

        private bool OnPreviousPageClick()
        {
            if (currentPage == 0)
            {
                return true;
            }

            currentPage--;
            UpdatePage();
            return true;
        }

        private bool OnNextPageClick()
        {
            int pageCount = Math.Max(1, (int)Math.Ceiling(rows.Length / (double)RowsPerPage));
            if (currentPage >= pageCount - 1)
            {
                return true;
            }

            currentPage++;
            UpdatePage();
            return true;
        }

        private void UpdatePage()
        {
            SingleComposer.GetRichtext("counterMaterials").SetNewText(BuildMaterialPageText(), CairoFont.WhiteDetailText());
            SingleComposer.GetRichtext("counterCounts").SetNewText(BuildCountPageText(), CairoFont.WhiteDetailText());
            SingleComposer.GetDynamicText("counterPage").SetNewText(BuildPageLabel());
        }

        private static void AddCount(Dictionary<string, int> counts, string blockCode, int amount)
        {
            if (counts.TryGetValue(blockCode, out int existing))
            {
                counts[blockCode] = existing + amount;
                return;
            }

            counts[blockCode] = amount;
        }

        private bool OnCloseClick()
        {
            TryClose();
            return true;
        }

        private void OnTitleBarCloseClicked()
        {
            TryClose();
        }

        private readonly record struct BlockCounterRow(string Name, int Count);
    }
}
