namespace Trecs
{
    /// <summary>
    /// Read-only single-entity component accessor for use in Burst jobs. Wraps a buffer
    /// and index pair, exposing the component via <see cref="Value"/>. Obtained from
    /// <c>[FromWorld]</c> fields on job structs.
    /// </summary>
    public readonly struct ComponentRead<T>
        where T : unmanaged, IEntityComponent
    {
        readonly ComponentBufferRead<T> _buffer;
        readonly int _index;

        public ComponentRead(ComponentBufferRead<T> buffer, int index)
        {
            _buffer = buffer;
            _index = index;
        }

        public ref readonly T Value
        {
            get => ref _buffer[_index];
        }
    }
}
