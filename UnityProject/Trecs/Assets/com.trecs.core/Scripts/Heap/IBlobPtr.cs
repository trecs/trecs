namespace Trecs
{
    /// <summary>
    /// Common interface for managed blob handles (<see cref="BlobRef{T}"/>),
    /// providing nullability checks, warm-up, asynchronous loading state
    /// queries, and disposal against the <see cref="BlobCache"/>.
    /// </summary>
    public interface IBlobPtr : IBlobAnchor
    {
        bool IsNull { get; }

        bool CanGet(BlobCache blobCache);

        void WarmUp(BlobCache blobCache);
        BlobLoadingState GetLoadingState(BlobCache blobCache);
    }
}
