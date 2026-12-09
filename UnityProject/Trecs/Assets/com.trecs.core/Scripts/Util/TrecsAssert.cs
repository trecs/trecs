using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unity.Burst;

namespace Trecs.Internal
{
    /// <summary>
    /// Checks of the caller's code. They compile in only where
    /// <c>ENABLE_UNITY_COLLECTIONS_CHECKS</c> (the editor) or <c>UNITY_DOTS_DEBUG</c> (opt-in for
    /// players) is defined; elsewhere the call and its arguments are gone. Burst also drops them when
    /// its safety checks are off. Arguments must not write. A check of external data, or of a state
    /// the developer cannot rule out, throws instead.
    ///
    /// Format strings use <c>string.Format</c> placeholders; generic overloads do not box. A failed
    /// check throws <see cref="InvalidOperationException"/>: in C# with the formatted message, in
    /// Burst with an empty one. Burst takes text only from a literal at the <c>throw</c>, so a check
    /// that Burst code reaches is a <c>[Conditional]</c> check method with the condition and an
    /// interpolated literal message, as in Unity Collections.
    /// </summary>
    public static class TrecsAssert
    {
        public static bool IsEnabled =>
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            true;
#else
            false;
#endif

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That(bool condition)
        {
            if (!condition)
            {
                ThrowManaged("Assert failed");
                throw new InvalidOperationException("Assert failed");
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That(bool condition, string message)
        {
            if (!condition)
            {
                ThrowManaged(message);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That<T>(bool condition, string message, T arg1)
        {
            if (!condition)
            {
                ThrowManagedFormatted(message, arg1);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That<T1, T2>(bool condition, string message, T1 arg1, T2 arg2)
        {
            if (!condition)
            {
                ThrowManagedFormatted(message, arg1, arg2);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That<T1, T2, T3>(
            bool condition,
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3
        )
        {
            if (!condition)
            {
                ThrowManagedFormatted(message, arg1, arg2, arg3);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That<T1, T2, T3, T4>(
            bool condition,
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3,
            T4 arg4
        )
        {
            if (!condition)
            {
                ThrowManagedFormatted(message, arg1, arg2, arg3, arg4);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void That<T1, T2, T3, T4, T5>(
            bool condition,
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3,
            T4 arg4,
            T5 arg5
        )
        {
            if (!condition)
            {
                ThrowManagedFormatted(message, arg1, arg2, arg3, arg4, arg5);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsEqual<T>(T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected!, actual!))
            {
                ThrowManagedIsEqual(expected!, actual!, "Not equal");
                throw new InvalidOperationException("Not equal");
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsEqual<T>(T expected, T actual, string message)
            where T : notnull
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                ThrowManagedIsEqual(expected, actual, message);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsEqual<T1, T2, T3>(
            T1 expected,
            T1 actual,
            string message,
            T2 arg1,
            T3 arg2
        )
            where T1 : notnull
        {
            if (!EqualityComparer<T1>.Default.Equals(expected, actual))
            {
                ThrowManagedIsEqualFormatted(expected, actual, message, arg1, arg2);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotEqual<T>(T expected, T actual)
            where T : notnull
        {
            if (EqualityComparer<T>.Default.Equals(expected, actual))
            {
                ThrowManagedIsEqual(expected, actual, "Equal");
                throw new InvalidOperationException("Equal");
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotEqual<T>(T expected, T actual, string message)
            where T : notnull
        {
            if (EqualityComparer<T>.Default.Equals(expected, actual))
            {
                ThrowManagedIsEqual(expected, actual, message);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNull<T>(T value)
        {
            if (value != null)
            {
                ThrowManaged("Expected null");
                throw new InvalidOperationException("Expected null");
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNull<T>(T value, string message)
            where T : class
        {
            if (value != null)
            {
                ThrowManaged(message);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNull<T1, T2>(T1 value, string message, T2 arg1)
            where T1 : class
        {
            if (value != null)
            {
                ThrowManagedFormatted(message, arg1);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotNull<T>(T value)
            where T : class
        {
            if (value == null)
            {
                ThrowManaged("Expected non-null");
                throw new InvalidOperationException("Expected non-null");
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotNull<T>(T value, string message)
            where T : class
        {
            if (value == null)
            {
                ThrowManaged(message);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotNull<T1, T2>(T1 value, string message, T2 arg1)
            where T1 : class
        {
            if (value == null)
            {
                ThrowManagedFormatted(message, arg1);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotNull<T1, T2, T3>(T1 value, string message, T2 arg1, T3 arg2)
            where T1 : class
        {
            if (value == null)
            {
                ThrowManagedFormatted(message, arg1, arg2);
                throw new InvalidOperationException(message);
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        public static void IsNotNull<T1, T2, T3, T4>(
            T1 value,
            string message,
            T2 arg1,
            T3 arg2,
            T4 arg3
        )
            where T1 : class
        {
            if (value == null)
            {
                ThrowManagedFormatted(message, arg1, arg2, arg3);
                throw new InvalidOperationException(message);
            }
        }

        // In C# these throw first, with the formatted message. Burst discards them and throws the
        // same type: Burst turns any other type into this one.

        [BurstDiscard]
        static void ThrowManaged(string message) => throw new InvalidOperationException(message);

        [BurstDiscard]
        static void ThrowManagedFormatted<T>(string message, T arg1) =>
            throw new InvalidOperationException(string.Format(message, arg1));

        [BurstDiscard]
        static void ThrowManagedFormatted<T1, T2>(string message, T1 arg1, T2 arg2) =>
            throw new InvalidOperationException(string.Format(message, arg1, arg2));

        [BurstDiscard]
        static void ThrowManagedFormatted<T1, T2, T3>(string message, T1 arg1, T2 arg2, T3 arg3) =>
            throw new InvalidOperationException(string.Format(message, arg1, arg2, arg3));

        [BurstDiscard]
        static void ThrowManagedFormatted<T1, T2, T3, T4>(
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3,
            T4 arg4
        ) => throw new InvalidOperationException(string.Format(message, arg1, arg2, arg3, arg4));

        [BurstDiscard]
        static void ThrowManagedFormatted<T1, T2, T3, T4, T5>(
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3,
            T4 arg4,
            T5 arg5
        ) =>
            throw new InvalidOperationException(
                string.Format(message, arg1, arg2, arg3, arg4, arg5)
            );

        [BurstDiscard]
        static void ThrowManagedIsEqual<T>(T expected, T actual, string message) =>
            throw new InvalidOperationException(
                string.Format(
                    "{0}\nExpected (left): {1}, Actual (right): {2}",
                    message,
                    expected,
                    actual
                )
            );

        [BurstDiscard]
        static void ThrowManagedIsEqualFormatted<T1, T2, T3>(
            T1 expected,
            T1 actual,
            string message,
            T2 arg1,
            T3 arg2
        ) => ThrowManagedIsEqual(expected, actual, string.Format(message, arg1, arg2));

        public static TrecsException CreateException(string message) => new(message);

        public static TrecsException CreateException<T>(string message, T arg1) =>
            new(string.Format(message, arg1));

        public static TrecsException CreateException<T1, T2>(string message, T1 arg1, T2 arg2) =>
            new(string.Format(message, arg1, arg2));

        public static TrecsException CreateException<T1, T2, T3>(
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3
        ) => new(string.Format(message, arg1, arg2, arg3));

        public static TrecsException CreateException<T1, T2, T3, T4>(
            string message,
            T1 arg1,
            T2 arg2,
            T3 arg3,
            T4 arg4
        ) => new(string.Format(message, arg1, arg2, arg3, arg4));

        public static TrecsException CreateException(string message, params object[] args) =>
            new(string.Format(message, args));
    }
}
