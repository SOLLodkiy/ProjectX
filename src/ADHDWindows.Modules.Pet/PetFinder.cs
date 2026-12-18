namespace ADHDWindows.Modules.Pet;

/// <summary>Выбирает находки. Их число зависит от длины отсутствия и возраста, а что это — от характера.</summary>
public sealed class PetFinder(PetFindRules rules, Random random)
{
    public int Count(TimeSpan absence, PetAge age) =>
        Math.Min(age.Finds, rules.AbsenceMinutes.Count(minutes => absence.TotalMinutes >= minutes));

    /// <param name="count">Сколько находок.</param>
    /// <param name="trait">Характер, null — находки обычные.</param>
    /// <param name="boosters">Есть кому включить бустер.</param>
    /// <param name="cosmetics">Есть косметика, которой у игрока ещё нет. За одно отсутствие бывает не больше одной.</param>
    public IReadOnlyList<PetLoot> Roll(int count, PetTrait? trait, bool boosters, bool cosmetics)
    {
        var found = new List<PetLoot>();
        for (var i = 0; i < count; i++)
        {
            var loot = (trait?.Loot ?? rules.Loot)
                .Where(item => item.Kind switch
                {
                    PetLootKinds.Booster => boosters,
                    PetLootKinds.Cosmetic => cosmetics,
                    _ => true,
                })
                .ToList();
            if (loot.Count == 0)
            {
                break;
            }

            var roll = random.NextDouble() * loot.Sum(item => item.Weight);
            var picked = loot[^1];
            foreach (var item in loot)
            {
                roll -= item.Weight;
                if (roll < 0)
                {
                    picked = item;
                    break;
                }
            }

            cosmetics &= picked.Kind != PetLootKinds.Cosmetic;
            found.Add(picked);
        }

        return found;
    }
}
