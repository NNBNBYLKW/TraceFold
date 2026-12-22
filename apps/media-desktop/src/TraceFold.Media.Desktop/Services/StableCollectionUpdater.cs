using System.Collections.ObjectModel;

namespace TraceFold.Media.Desktop.Services;

public static class StableCollectionUpdater
{
    public static bool ApplyById<T, TKey>(
        ObservableCollection<T> target,
        IReadOnlyList<T> desired,
        Func<T, TKey> keySelector)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(keySelector);

        HashSet<TKey> desiredKeys = desired
            .Select(keySelector)
            .ToHashSet();
        bool changed = false;

        for (int index = target.Count - 1; index >= 0; index--)
        {
            if (!desiredKeys.Contains(keySelector(target[index])))
            {
                target.RemoveAt(index);
                changed = true;
            }
        }

        for (int index = 0; index < desired.Count; index++)
        {
            T expected = desired[index];
            TKey key = keySelector(expected);
            int currentIndex = -1;
            for (int candidate = index; candidate < target.Count; candidate++)
            {
                if (EqualityComparer<TKey>.Default.Equals(
                    keySelector(target[candidate]),
                    key))
                {
                    currentIndex = candidate;
                    break;
                }
            }

            if (currentIndex < 0)
            {
                target.Insert(index, expected);
                changed = true;
                continue;
            }

            if (!ReferenceEquals(target[currentIndex], expected))
            {
                target[currentIndex] = expected;
                changed = true;
            }

            if (currentIndex != index)
            {
                target.Move(currentIndex, index);
                changed = true;
            }
        }

        return changed;
    }
}
