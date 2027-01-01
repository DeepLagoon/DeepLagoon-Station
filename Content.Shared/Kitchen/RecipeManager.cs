using System.Linq;
using Robust.Shared.Prototypes;

namespace Content.Shared.Kitchen
{
    public sealed partial class RecipeManager
    {
        [Dependency] private IPrototypeManager _prototypeManager = default!;

        public List<FoodRecipePrototype> Recipes { get; private set; } = new();

        public void Initialize()
        {
            // The IoC manager and prototype manager share the server lifetime.
            // Keep at most one subscription if initialized again.
            _prototypeManager.PrototypesReloaded -= OnPrototypesReloaded;
            _prototypeManager.PrototypesReloaded += OnPrototypesReloaded;
            RebuildRecipes();
        }

        private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
        {
            if (args.WasModified<FoodRecipePrototype>())
                RebuildRecipes();
        }

        private void RebuildRecipes()
        {
            var recipes = new List<FoodRecipePrototype>();
            foreach (var item in _prototypeManager.EnumeratePrototypes<FoodRecipePrototype>())
            {
                if (!item.SecretRecipe)
                    recipes.Add(item);
            }

            recipes.Sort(new RecipeComparer());
            Recipes = recipes;
        }
        /// <summary>
        /// Check if a prototype ids appears in any of the recipes that exist.
        /// </summary>
        public bool SolidAppears(string solidId)
        {
            return Recipes.Any(recipe => recipe.IngredientsSolids.ContainsKey(solidId));
        }

        private sealed class RecipeComparer : Comparer<FoodRecipePrototype>
        {
            public override int Compare(FoodRecipePrototype? x, FoodRecipePrototype? y)
            {
                if (x == null || y == null)
                {
                    return 0;
                }

                var nx = x.IngredientCount();
                var ny = y.IngredientCount();
                return -nx.CompareTo(ny);
            }
        }
    }
}
