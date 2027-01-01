namespace Content.Shared.Construction.Steps
{
    [ImplicitDataDefinitionForInheritors]
    public abstract partial class EntityInsertConstructionGraphStep : ConstructionGraphStep
    {
        [DataField("store")] public string Store { get; private set; } = string.Empty;

        /// <summary>
        /// Final ingredient of a hand-assembled meal. The host food and this item
        /// are consumed together when the graph replaces the host with a new dish.
        /// Mutually exclusive with storing the item for later deconstruction.
        /// </summary>
        [DataField] public bool PrepareMeal { get; private set; }

        public abstract bool EntityValid(EntityUid uid, IEntityManager entityManager, IComponentFactory compFactory);
    }
}
