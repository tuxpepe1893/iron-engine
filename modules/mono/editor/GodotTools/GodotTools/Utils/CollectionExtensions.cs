using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace GodotTools.Utils
{
    public static class CollectionExtensions
    {
        [return: NotNullIfNotNull("orElse")]
        public static T? SelectFirstNotNull<T>(this IEnumerable<T> enumerable, Func<T, T?> predicate, T? orElse = null)
            where T : class
        {
            foreach (T elem in enumerable)
            {
                T? result = predicate(elem);
                if (result != null)
                    return result;
            }

            return orElse;
        }
    }
}
