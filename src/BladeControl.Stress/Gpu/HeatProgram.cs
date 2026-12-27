namespace BladeControl.Stress.Gpu;

/// <summary>How much memory the work reads and how long one thread of it calculates.</summary>
/// <param name="SourceValues">
/// How many values of 16 bytes there are to read. A power of two, and at least 64.
/// </param>
/// <param name="MostGroups">The largest piece, in groups of 64 threads.</param>
/// <param name="Rounds">How many rounds every thread calculates.</param>
internal sealed record HeatWorkSize(int SourceValues, int MostGroups, int Rounds)
{
    /// <summary>
    /// 128 MB, more than the card keeps close to its cores, so that its memory works too. The
    /// largest piece is Direct3D's own limit for one call.
    /// </summary>
    internal static readonly HeatWorkSize Full =
        new(SourceValues: 8 * 1024 * 1024, MostGroups: 65_535, Rounds: HeatProgram.MostRounds);
}

/// <summary>The program that the graphics card runs. Windows compiles it when the load starts.</summary>
/// <remarks>
/// <para>Every thread turns four pairs of numbers round and round. The numbers keep changing and
/// stay small, so there is nothing that the card could skip. Every 16 rounds it reads memory from
/// another place.</para>
/// <para>A hung card is not always rescued by Windows, so the program itself cannot run long: the
/// number of rounds has a limit in the text below, whatever it is told from outside.</para>
/// </remarks>
internal static class HeatProgram
{
    internal const int ThreadsPerGroup = 64;
    internal const int MostRounds = 2048;

    /// <summary>How far a pair is turned per round.</summary>
    internal const float Turn = 0.7f;

    /// <summary>How much of the memory's value is mixed in.</summary>
    internal const float Mix = 1f / 64f;

    internal const string Source = """
        cbuffer Settings : register(b0)
        {
            uint Rounds;
            uint Mask;
            float Turn;
            float Mix;
            uint First;
        };

        StructuredBuffer<float4> Memory : register(t0);
        RWStructuredBuffer<float4> Result : register(u0);
        RWStructuredBuffer<float4> Filled : register(u1);

        static const uint MostRounds = 2048;

        // A number from -1 to 1 that looks like chance and is the same on every card.
        float Scatter(uint x)
        {
            x = x * 1664525u + 1013904223u;
            x ^= x >> 15;
            x *= 2654435761u;
            x ^= x >> 13;
            return (float)(x >> 8) * (1.0f / 8388608.0f) - 1.0f;
        }

        [numthreads(64, 1, 1)]
        void Fill(uint3 id : SV_DispatchThreadID)
        {
            uint at = First + id.x;
            uint x = at * 4u;
            Filled[at] = float4(Scatter(x), Scatter(x + 1u), Scatter(x + 2u), Scatter(x + 3u));
        }

        [numthreads(64, 1, 1)]
        void Work(uint3 id : SV_DispatchThreadID)
        {
            uint at = id.x * 2654435761u;
            float4 a0 = Memory[at & Mask];
            float4 b0 = Memory[(at + 1u) & Mask];
            float4 a1 = Memory[(at + 2u) & Mask];
            float4 b1 = Memory[(at + 3u) & Mask];
            float4 a2 = Memory[(at + 4u) & Mask];
            float4 b2 = Memory[(at + 5u) & Mask];
            float4 a3 = Memory[(at + 6u) & Mask];
            float4 b3 = Memory[(at + 7u) & Mask];

            uint rounds = min(Rounds, MostRounds);
            [loop]
            for (uint i = 0u; i < rounds; i++)
            {
                a0 = mad(b0, Turn, a0);
                b0 = mad(a0, -Turn, b0);
                a1 = mad(b1, Turn, a1);
                b1 = mad(a1, -Turn, b1);
                a2 = mad(b2, Turn, a2);
                b2 = mad(a2, -Turn, b2);
                a3 = mad(b3, Turn, a3);
                b3 = mad(a3, -Turn, b3);

                [branch]
                if ((i & 15u) == 0u)
                {
                    at = at * 1664525u + 1013904223u;
                    a0 = mad(Memory[at & Mask], Mix, a0);
                }
            }

            Result[id.x] = a0 + b0 + a1 + b1 + a2 + b2 + a3 + b3;
        }
        """;
}
