using System;

internal static class MimicChestRules
{
    internal const int Rows = 3, Columns = 5, Wild = 8;
    internal const int StartingBalance = 135, SpinCost = 5, FreeSpins = 10;
    internal const int EpicBonusWin = 30, LegendaryBonusWin = 130;
    internal static readonly string[] SymbolNames =
        { "torch", "shield", "sword", "potion", "scroll", "key", "crown", "d20", "wild" };

    internal static readonly int[][] Lines =
    {
        new[] { 1, 1, 1, 1, 1 }, new[] { 0, 0, 0, 0, 0 },
        new[] { 2, 2, 2, 2, 2 }, new[] { 0, 1, 2, 1, 0 }, new[] { 2, 1, 0, 1, 2 }
    };

    internal static readonly int[,] Pays =
    {
        { 6, 16, 47 }, { 8, 21, 58 }, { 10, 26, 73 }, { 11, 31, 84 },
        { 14, 36, 99 }, { 16, 42, 113 }, { 21, 55, 146 }, { 26, 69, 183 }
    };

    internal static readonly int[,] BonusPays =
    {
        { 4, 10, 31 }, { 5, 14, 38 }, { 7, 17, 47 }, { 7, 20, 55 },
        { 9, 23, 64 }, { 10, 27, 73 }, { 14, 36, 95 }, { 17, 45, 119 }
    };

    // Cumulative weights of the regular symbols. Wild occupies the remaining range.
    private static readonly int[] SymbolCutoffs = { 210, 370, 510, 630, 740, 830, 900, 950 };

    internal static int[,] Roll(Random random, bool bonus = false)
    {
        var grid = new int[Rows, Columns];
        int totalWeight = SymbolCutoffs[Wild - 1] + (bonus ? 20 : 45);
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                int roll = random.Next(totalWeight);
                int symbol = 0;
                while (symbol < Wild && roll >= SymbolCutoffs[symbol]) symbol++;
                grid[row, column] = symbol;
            }
        return grid;
    }

    internal static bool StartsBonus(int[,] grid)
    {
        int count = 0;
        foreach (int symbol in grid)
            if (symbol == Wild && ++count == 3) return true;
        return false;
    }

    internal static int CaptureWilds(int[,] grid, int captured)
    {
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                int cell = CellBit(row, column);
                if (grid[row, column] == Wild) captured |= cell;
                if ((captured & cell) != 0) grid[row, column] = Wild;
            }
        return captured;
    }

    internal static bool IsCaptured(int captured, int row, int column) =>
        (captured & CellBit(row, column)) != 0;

    private static int CellBit(int row, int column) => 1 << (row * Columns + column);

    internal static int MigrateCaptured(int oldMask)
    {
        int captured = 0;
        for (int column = 0; column < Columns; column++)
        {
            int oldRow = ((oldMask >> (2 * column)) & 3) - 1;
            if (oldRow >= 0) captured |= CellBit(oldRow, column);
        }
        return captured;
    }

    internal static int Rarity(int bonusWin) => bonusWin switch
    {
        < EpicBonusWin => 1,
        < LegendaryBonusWin => 2,
        _ => 3
    };

    internal static int Evaluate(int[,] grid, int[] lengths, bool bonus = false)
    {
        var pays = bonus ? BonusPays : Pays;
        int total = 0;
        for (int line = 0; line < Lines.Length; line++)
        {
            int best = 0, bestLength = 0;
            for (int symbol = 0; symbol < Wild; symbol++)
            {
                int length = 0;
                while (length < Columns)
                {
                    int cell = grid[Lines[line][length], length];
                    if (cell != symbol && cell != Wild) break;
                    length++;
                }
                if (length < 3 || pays[symbol, length - 3] <= best) continue;
                best = pays[symbol, length - 3];
                bestLength = length;
            }
            lengths[line] = bestLength;
            total += best;
        }
        return total;
    }
}
