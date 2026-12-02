namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameTargetSound
{
    // MT19937 with the single-word seed and 53-bit output used by the stand.
    // Copyright (c) 1997–2002 Makoto Matsumoto and Takuji Nishimura.
    // License: Licenses/texts/ThrowingGame-MT19937-LICENSE.txt.
    private sealed class Noise
    {
        private const int StateSize = 624;
        private const uint UpperBit = 0x80000000;
        private readonly uint[] _state = new uint[StateSize];
        private int _next = StateSize;

        internal Noise(uint seed)
        {
            unchecked
            {
                _state[0] = 19650218;
                for (var i = 1; i < StateSize; i++)
                    _state[i] = 1812433253 * SeedMix(i) + (uint)i;

                var index = 1;
                for (var i = 0; i < StateSize; i++)
                {
                    _state[index] = (_state[index] ^ (1664525 * SeedMix(index))) + seed;
                    index = NextSeedIndex(index);
                }
                for (var i = 1; i < StateSize; i++)
                {
                    _state[index] = (_state[index] ^ (1566083941 * SeedMix(index))) - (uint)index;
                    index = NextSeedIndex(index);
                }
                _state[0] = UpperBit;
            }
        }

        internal double NextSigned()
        {
            var high = NextWord() >> 5;
            var low = NextWord() >> 6;
            return 2 * ((high * 67108864d + low) / 9007199254740992d) - 1;
        }

        private uint SeedMix(int index)
        {
            var previous = _state[index - 1];
            return previous ^ (previous >> 30);
        }

        private int NextSeedIndex(int index)
        {
            if (index + 1 < StateSize) return index + 1;
            _state[0] = _state[^1];
            return 1;
        }

        private uint NextWord()
        {
            if (_next == StateSize)
            {
                for (var i = 0; i < StateSize; i++)
                {
                    var joined = (_state[i] & UpperBit) | (_state[(i + 1) % StateSize] & ~UpperBit);
                    _state[i] = _state[(i + 397) % StateSize] ^ (joined >> 1) ^ ((joined & 1) == 0 ? 0u : 0x9908b0dfu);
                }
                _next = 0;
            }

            var value = _state[_next++];
            value ^= value >> 11;
            value ^= (value << 7) & 0x9d2c5680;
            value ^= (value << 15) & 0xefc60000;
            return value ^ (value >> 18);
        }
    }
}
