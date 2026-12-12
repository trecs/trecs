using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Trecs
{
    /// <summary>
    /// Relative pointer to a single unmanaged <typeparamref name="T"/> inside a
    /// <see cref="BlobBuilder"/> allocation, reached via a self-relative byte offset.
    /// Single-element counterpart to <see cref="BlobArray{T}"/>. Matches Unity DOTS
    /// <c>BlobPtr&lt;T&gt;</c>. Store the enclosing blob root behind a
    /// <see cref="NativeBlobRef{T}"/>.
    /// </summary>
    [NonCopyable]
    [StructLayout(LayoutKind.Sequential)]
    public readonly unsafe struct BlobPtr<T>
        where T : unmanaged
    {
        internal readonly int m_OffsetPtr;

        public bool IsValid => m_OffsetPtr != 0;

        public ref readonly T Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                CheckValid();
                fixed (int* thisPtr = &m_OffsetPtr)
                {
                    return ref *(T*)((byte*)thisPtr + m_OffsetPtr);
                }
            }
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void CheckValid()
        {
            if (!IsValid)
                throw new InvalidOperationException(
                    "BlobPtr<T> dereferenced before BlobBuilder.Allocate populated it"
                );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* GetUnsafePtr()
        {
            fixed (int* thisPtr = &m_OffsetPtr)
            {
                return (T*)((byte*)thisPtr + m_OffsetPtr);
            }
        }
    }
}
