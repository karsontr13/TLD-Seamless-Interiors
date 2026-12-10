namespace SeamlessInteriors
{
    // One hand-made camera group for the views in. See BuildingWindowOverride.ViewInGroups.
    internal sealed class OutsideInHandGroup
    {
        public int[] Panes;                 // the mod's pane indices for the shell (the dev tags' numbers)
        public string[] HideWhileRendering; // room objects switched off for this camera: a name, or a name and its "(n)" clones

        // For a room piece with several copies, the copy nearest this group's room glass is the one whose named children and materials are hidden while this camera renders.
        public string NearestCopyOf;
        public string[] NearestCopyHideChildren;
        public string[] NearestCopyClearMaterials;
    }
}
