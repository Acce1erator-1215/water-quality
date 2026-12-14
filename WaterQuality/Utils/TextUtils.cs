using WaterQuality.Models;
using System.Windows;

namespace WaterQuality.Utils
{
    static internal class TextUtils
    {
        private static void ProcessTextOutputPlayerList(ref string list, int count, string strNone, string strDelimter)
        {
            if (count > 0)
            {
                list = list.Remove(list.LastIndexOf(strDelimter));
            }
            if (list == "")
            {
                list = strNone;
            }
        }

        public static string GenerateGeneralStatisticsOutputText(Battlefield battlefield)
        {
            string? strNone = Application.Current.FindResource("StringNone") as string;
            string strDelimter = Properties.Settings.Default.OutputTextDelimiter;
            if (strDelimter == "")
            {
                strDelimter = " ";
            }

            string allyHiddenList = "";
            string allyApeList = "";
            string allyUnicumList = "";
            int allyHiddenCount = 0;
            int allyApeCount = 0;
            int allyUnicumCount = 0;

            foreach (Player p in battlefield.Allies)
            {
                double winrate = (Properties.Settings.Default.WinrateTypeUsed == 0) ? p.AccountWinrate : p.WeightedWinrate;
                if (p.Relation == "0" && Properties.Settings.Default.OutputTextExcludeSelf)
                {
                    continue;
                }
                if (p.IsHidden)
                {
                    if (Properties.Settings.Default.OutputTextShortMode && battlefield.Allies.FindAll(x => x.ShipName == p.ShipName).Count <= 1)
                    {
                        allyHiddenList = $"{allyHiddenList}{p.ShipName}{strDelimter}";
                    }
                    else
                    {
                        allyHiddenList = $"{allyHiddenList}{p.ShipName}({p.Name}){strDelimter}";
                    }
                    allyHiddenCount++;
                }
                if (!p.IsHidden)
                {
                    if (winrate >= 0 && winrate <= Properties.Settings.Default.ApeWinrateThreshold / 100 && p.Battles >= Properties.Settings.Default.ApeBattleCountThreshold)
                    {
                        if (Properties.Settings.Default.OutputTextShortMode && battlefield.Allies.FindAll(x => x.ShipName == p.ShipName).Count <= 1)
                        {
                            allyApeList = $"{allyApeList}{p.ShipName}{strDelimter}";
                        }
                        else
                        {
                            allyApeList = $"{allyApeList}{p.ShipName}({p.Name}){strDelimter}";
                        }
                        allyApeCount++;
                    }
                    if (winrate > Properties.Settings.Default.UnicumWinrateThreshold / 100 && p.Battles >= Properties.Settings.Default.UnicumBattleCountThreshold)
                    {
                        if (Properties.Settings.Default.OutputTextShortMode && battlefield.Allies.FindAll(x => x.ShipName == p.ShipName).Count <= 1)
                        {
                            allyUnicumList = $"{allyUnicumList}{p.ShipName}{strDelimter}";
                        }
                        else
                        {
                            allyUnicumList = $"{allyUnicumList}{p.ShipName}({p.Name}){strDelimter}";
                        }
                        allyUnicumCount++;
                    }
                }
            }

            ProcessTextOutputPlayerList(ref allyHiddenList, allyHiddenCount, strNone!, strDelimter);
            ProcessTextOutputPlayerList(ref allyApeList, allyApeCount, strNone!, strDelimter);
            ProcessTextOutputPlayerList(ref allyUnicumList, allyUnicumCount, strNone!, strDelimter);

            string enemyHiddenList = "";
            string enemyApeList = "";
            string enemyUnicumList = "";
            int enemyHiddenCount = 0;
            int enemyApeCount = 0;
            int enemyUnicumCount = 0;

            foreach (Player p in battlefield.Enemies)
            {
                double winrate = (Properties.Settings.Default.WinrateTypeUsed == 0) ? p.AccountWinrate : p.WeightedWinrate;
                if (p.IsHidden)
                {
                    if (Properties.Settings.Default.OutputTextShortMode && battlefield.Enemies.FindAll(x => x.ShipName == p.ShipName).Count <= 1)
                    {
                        enemyHiddenList = $"{enemyHiddenList}{p.ShipName}{strDelimter}";
                    }
                    else
                    {
                        enemyHiddenList = $"{enemyHiddenList}{p.ShipName}({p.Name}){strDelimter}";
                    }
                    enemyHiddenCount++;
                }
                if (!p.IsHidden)
                {
                    if (winrate >= 0 && winrate <= Properties.Settings.Default.ApeWinrateThreshold / 100 && p.Battles >= Properties.Settings.Default.ApeBattleCountThreshold)
                    {
                        if (Properties.Settings.Default.OutputTextShortMode && battlefield.Enemies.FindAll(x => x.ShipName == p.ShipName).Count <= 1)
                        {
                            enemyApeList = $"{enemyApeList}{p.ShipName}{strDelimter}";
                        }
                        else
                        {
                            enemyApeList = $"{enemyApeList}{p.ShipName}({p.Name}){strDelimter}";
                        }
                        enemyApeCount++;
                    }
                    if (winrate > Properties.Settings.Default.UnicumWinrateThreshold / 100 && p.Battles >= Properties.Settings.Default.UnicumBattleCountThreshold)
                    {
                        if (Properties.Settings.Default.OutputTextShortMode && battlefield.Enemies.FindAll(x => x.ShipName == p.ShipName).Count <= 1)
                        {
                            enemyUnicumList = $"{enemyUnicumList}{p.ShipName}{strDelimter}";
                        }
                        else
                        {
                            enemyUnicumList = $"{enemyUnicumList}{p.ShipName}({p.Name}){strDelimter}";
                        }
                        enemyUnicumCount++;
                    }
                }
            }

            ProcessTextOutputPlayerList(ref enemyHiddenList, enemyHiddenCount, strNone!, strDelimter);
            ProcessTextOutputPlayerList(ref enemyApeList, enemyApeCount, strNone!, strDelimter);
            ProcessTextOutputPlayerList(ref enemyUnicumList, enemyUnicumCount, strNone!, strDelimter);

            string outputText = Properties.Settings.Default.OutputTextTemplateGeneralStatistics;
            // Localize the shipped templates only. Keep user-written output intact.
            if (outputText == "我方高勝率艦艇：{AllyUnicumList}。我方低勝率艦艇：{AllyApeList}。我方隱藏戰績：{AllyHiddenList}。敵方高勝率艦艇：{EnemyUnicumList}。敵方低勝率艦艇：{EnemyApeList}。敵方隱藏戰績：{EnemyHiddenList}。" ||
                outputText == (string)Properties.Settings.Default.Properties["OutputTextTemplateGeneralStatistics"].DefaultValue)
            {
                string Team(string label, string side) =>
                    $"{Application.Current.FindResource(label)}\n" +
                    $"{Application.Current.FindResource("CompareHigh")} · {{{side}UnicumList}}\n" +
                    $"{Application.Current.FindResource("CompareLow")} · {{{side}ApeList}}\n" +
                    $"{Application.Current.FindResource("CompareHidden")} · {{{side}HiddenList}}";
                outputText = Team("LabelAllies", "Ally") + "\n\n" + Team("LabelEnemies", "Enemy");
            }
            outputText = outputText.Replace("{ApeWinrateThreshold}", (Properties.Settings.Default.ApeWinrateThreshold / 100).ToString("p1"));
            outputText = outputText.Replace("{UnicumWinrateThreshold}", (Properties.Settings.Default.UnicumWinrateThreshold / 100).ToString("p1"));
            outputText = outputText.Replace("{AllyHiddenList}", allyHiddenList);
            outputText = outputText.Replace("{AllyApeList}", allyApeList);
            outputText = outputText.Replace("{AllyUnicumList}", allyUnicumList);
            outputText = outputText.Replace("{AllyPositiveWatchList}", strNone);
            outputText = outputText.Replace("{AllyNegtiveWatchList}", strNone);
            outputText = outputText.Replace("{AllyCheaterWatchList}", strNone);
            outputText = outputText.Replace("{EnemyHiddenList}", enemyHiddenList);
            outputText = outputText.Replace("{EnemyApeList}", enemyApeList);
            outputText = outputText.Replace("{EnemyUnicumList}", enemyUnicumList);
            outputText = outputText.Replace("{EnemyPositiveWatchList}", strNone);
            outputText = outputText.Replace("{EnemyNegtiveWatchList}", strNone);
            outputText = outputText.Replace("{EnemyCheaterWatchList}", strNone);
            outputText = outputText.Replace("{AllyHiddenCount}", allyHiddenCount.ToString());
            outputText = outputText.Replace("{AllyApeCount}", allyApeCount.ToString());
            outputText = outputText.Replace("{AllyUnicumCount}", allyUnicumCount.ToString());
            outputText = outputText.Replace("{AllyPositiveWatchCount}", "0");
            outputText = outputText.Replace("{AllyNegtiveWatchCount}", "0");
            outputText = outputText.Replace("{AllyCheaterWatchCount}", "0");
            outputText = outputText.Replace("{EnemyHiddenCount}", enemyHiddenCount.ToString());
            outputText = outputText.Replace("{EnemyApeCount}", enemyApeCount.ToString());
            outputText = outputText.Replace("{EnemyUnicumCount}", enemyUnicumCount.ToString());
            outputText = outputText.Replace("{EnemyPositiveWatchCount}", "0");
            outputText = outputText.Replace("{EnemyNegtiveWatchCount}", "0");
            outputText = outputText.Replace("{EnemyCheaterWatchCount}", "0");
            outputText = outputText.Replace("{AllyAvgAccountWinrate}", battlefield.AllyAvgAccountWinrate.ToString("p2"));
            outputText = outputText.Replace("{EnemyAvgAccountWinrate}", battlefield.EnemyAvgAccountWinrate.ToString("p2"));
            outputText = outputText.Replace("{AllyAvgWeightedWinrate}", battlefield.AllyAvgWeightedWinrate.ToString("p2"));
            outputText = outputText.Replace("{EnemyAvgWeightedWinrate}", battlefield.EnemyAvgWeightedWinrate.ToString("p2"));
            outputText = outputText.Replace("{AllyAvgBattles}", battlefield.AllyAvgBattleCount.ToString("f1"));
            outputText = outputText.Replace("{EnemyAvgBattles}", battlefield.EnemyAvgBattleCount.ToString("f1"));

            //split text every 140 char
            for (int i = outputText.Length / 140; i > 0; i--)
            {
                outputText = outputText.Insert(i * 140, "\n\n");
            }

            return outputText;
        }

        public static string GenerateParticularPlayerStatisticsOutputText(Player p)
        {
            string OutputText = Properties.Settings.Default.OutputTextTemplateParticularPlayerStatistics;
            OutputText = OutputText.Replace("{PlayerName}", p.Name);
            OutputText = OutputText.Replace("{ShipName}", p.ShipName);
            OutputText = OutputText.Replace("{ClanTag}", p.ClanTag);

            OutputText = OutputText.Replace("{AccountBattles}", p.Battles < 0 ? " - " : p.Battles.ToString());
            OutputText = OutputText.Replace("{ShipBattles}", p.ShipBattles < 0 ? " - " : p.ShipBattles.ToString());
            OutputText = OutputText.Replace("{AccountWinrate}", p.AccountWinrate < 0 ? " - " : p.AccountWinrate.ToString("p2"));
            OutputText = OutputText.Replace("{WeightedWinrate}", p.WeightedWinrate < 0 ? " - " : p.WeightedWinrate.ToString("p2"));
            OutputText = OutputText.Replace("{ShipWinrate}", p.ShipWinrate < 0 ? " - " : p.ShipWinrate.ToString("p2"));
            OutputText = OutputText.Replace("{ShipAvgDmg}", p.ShipAvgDmgPerBattle < 0 ? " - " : p.ShipAvgDmgPerBattle.ToString("f0"));
            return OutputText;
        }
    }
}
