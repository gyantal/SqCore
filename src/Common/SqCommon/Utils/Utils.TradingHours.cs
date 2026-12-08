using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace SqCommon;

public enum TradingHours { PreMarketTrading, RegularTrading, PostMarketTrading, Closed }

// many times we want to distinguish time from 0:00ET to 4:00ET, so PriorCloses are updated with Friday closesprices if we are in PrePreMarket, not only later at real PreMarket.
// TODO: replace TradingHours to TradingHoursEx in code
public enum TradingHoursEx { PrePreMarketTrading, PreMarketTrading, RegularTrading, PostMarketTrading, Closed }

public static partial class Utils
{
    static readonly string[] g_monthNames = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };
    static List<Tuple<DateTime, DateTime?>>? g_holidays = null;
    static DateTime g_holidaysDownloadDate = DateTime.MinValue;    // the last time we downloaded info from the internet

    public static TradingHours UsaTradingHoursNow_withoutHolidays()
    {
        DateTime etNow = Utils.ConvertTimeFromUtcToEt(DateTime.UtcNow);
        return UsaTradingHours_withoutHolidays(etNow);
    }

    // PreMarket: 4:00ET, Regular: 9:30ET, Post:16:00, Post-ends: 20:00
    public static TradingHours UsaTradingHours_withoutHolidays(DateTime p_timeET)
    {
        // we should use Holiday day data from Nasdaq website later. See code in SqLab.
        if (p_timeET.IsWeekend())
            return TradingHours.Closed;

        int nowTimeOnlySec = (p_timeET.Hour * 60 * 60) + (p_timeET.Minute * 60) + p_timeET.Second;
        if (nowTimeOnlySec < 4 * 60 * 60)
            return TradingHours.Closed;
        else if (nowTimeOnlySec < (9 * 60 * 60) + (30 * 60))
            return TradingHours.PreMarketTrading;
        else if (nowTimeOnlySec < 16 * 60 * 60)
            return TradingHours.RegularTrading;
        else if (nowTimeOnlySec < 20 * 60 * 60)
            return TradingHours.PostMarketTrading;
        else
            return TradingHours.Closed;
    }

    public static TradingHoursEx UsaTradingHoursExNow_withoutHolidays()
    {
        DateTime etNow = Utils.ConvertTimeFromUtcToEt(DateTime.UtcNow);
        return UsaTradingHoursEx_withoutHolidays(etNow);
    }

    // PreMarket: 4:00ET, Regular: 9:30ET, Post:16:00, Post-ends: 20:00
    public static TradingHoursEx UsaTradingHoursEx_withoutHolidays(DateTime p_timeET)
    {
        // we should use Holiday day data from Nasdaq website later. See code in SqLab.
        if (p_timeET.IsWeekend())
            return TradingHoursEx.Closed;

        int nowTimeOnlySec = (p_timeET.Hour * 60 * 60) + (p_timeET.Minute * 60) + p_timeET.Second;
        if (nowTimeOnlySec < 4 * 60 * 60)
            return TradingHoursEx.PrePreMarketTrading;
        else if (nowTimeOnlySec < (9 * 60 * 60) + (30 * 60))
            return TradingHoursEx.PreMarketTrading;
        else if (nowTimeOnlySec < 16 * 60 * 60)
            return TradingHoursEx.RegularTrading;
        else if (nowTimeOnlySec < 20 * 60 * 60)
            return TradingHoursEx.PostMarketTrading;
        else
            return TradingHoursEx.Closed;
    }

    public static bool IsInRegularUsaTradingHoursNow()
    {
        return IsInRegularUsaTradingHoursNow(TimeSpan.FromDays(3));
    }

    public static bool IsInRegularUsaTradingHoursNow(TimeSpan p_maxAllowedStaleness)
    {
        DateTime utcNow = DateTime.UtcNow;
        // 1. quick response for trivial case that works most of the time, that don't need DetermineUsaMarketTradingHours()
        DateTime utcNowET = Utils.ConvertTimeFromUtcToEt(utcNow);
        if (utcNowET.DayOfWeek == DayOfWeek.Saturday || utcNowET.DayOfWeek == DayOfWeek.Sunday)
            return false;
        DateTime openInET = new(utcNowET.Year, utcNowET.Month, utcNowET.Day, 9, 30, 0);
        if (utcNowET < openInET)
            return false;
        DateTime maxPossibleCloseInET = new(utcNowET.Year, utcNowET.Month, utcNowET.Day, 16, 0, 0); // usually it is 16:00, but when half-day trading, then it is 13:00
        if (utcNowET > maxPossibleCloseInET)
            return false;

        // 2. During RTH on weekdays, we have to be more thorough.
        bool isTradingHoursOK = Utils.DetermineUsaMarketTradingHours(utcNow, out bool isMarketTradingDay, out DateTime openTimeUtc, out DateTime closeTimeUtc, p_maxAllowedStaleness);
        if (!isTradingHoursOK)
        {
            Utils.Logger.Error("DetermineUsaMarketTradingHours() was not OK.");
            return false;
        }
        else
        {
            if (!isMarketTradingDay)
                return false;
            if (utcNow < openTimeUtc)
                return false;
            if (utcNow > closeTimeUtc)
                return false;

            return true;
        }
    }

    // the advantage of using https://www.nyse.com/trade/hours-calendars is that it not only gives back Early Closes, but the Holiday days too.
    // 2026: the page is a CMS table. Closed days are the cells; early closes are numbered footnotes ("Each market will close early at 1:00 p.m. ..."), not asterisks in the cell text.
    public static List<Tuple<DateTime, DateTime?>>? GetHolidaysAndHalfHolidaysOrderedWithCloseTimesInET(TimeSpan p_maxAllowedStaleness)
    {
        if ((g_holidays != null) && (DateTime.UtcNow - g_holidaysDownloadDate) < p_maxAllowedStaleness)
            return g_holidays;

        string? webPage = Utils.DownloadStringWithRetryAsync("https://www.nyse.com/trade/hours-calendars", 5, TimeSpan.FromSeconds(2), false).TurnAsyncToSyncTask();
        if (webPage == null)
        {
            if (g_holidays != null)
            {
                if ((DateTime.UtcNow - g_holidaysDownloadDate) < TimeSpan.FromDays(8))
                    return g_holidays;  // silently use the old data
                else
                {
                    // the g_holidays data is considered to be too old, but use it
                    Utils.Logger.Error(@"Failed 5x to download ""https://www.nyse.com/trade/hours-calendars"". We use older than 8 days g_holidays data. Which is OK, but take note of this. Check that that website works or not.");
                    return g_holidays;
                }
            }
            else
            {
                Utils.Logger.Error(@"Failed 5x to download ""https://www.nyse.com/trade/hours-calendars"". And there is no old g_holidays data to use. Null is returned.");
                return null;
            }
        }

        List<Tuple<DateTime, DateTime?>> holidays;
        try
        {
            holidays = ParseNyseHolidayCalendarPage(webPage);
        }
        catch (Exception ex)
        {
            string errorMsg = @"This error is expected once every year. Exception in GetHolidaysAndHalfHolidaysOrderedWithCloseTimesInET(). Probably the structure of https://www.nyse.com/trade/hours-calendars changed. Debug it in VS, recode and redeploy apps that call Utils.DetermineUsaMarketTradingHours(). Message: " + ex.Message;
            Utils.Logger.Error(errorMsg);
            throw new Exception(errorMsg);
        }

        if (holidays.Count == 0)
        {
            string errorMsg = @"This error is expected once every year. GetHolidaysAndHalfHolidaysOrderedWithCloseTimesInET() parsed zero holidays from https://www.nyse.com/trade/hours-calendars. Probably the structure of the page changed.";
            Utils.Logger.Error(errorMsg);
            throw new Exception(errorMsg);
        }

        g_holidays = holidays;
        g_holidaysDownloadDate = DateTime.UtcNow;
        Utils.Logger.Debug("NYSE holidays parsed (" + holidays.Count + "): " + string.Join("; ", holidays.Select(r => r.Item1.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (r.Item2 == null ? " closed" : " close " + r.Item2.Value.ToString("HH:mm", CultureInfo.InvariantCulture)))));
        return g_holidays;
    }

    private static List<Tuple<DateTime, DateTime?>> ParseNyseHolidayCalendarPage(string p_webPage)
    {
        if (!TryFindHolidayTable(p_webPage, out int tableStart, out int tableEnd))
            throw new InvalidOperationException("Holiday table with year columns was not found.");

        string tableHtml = p_webPage.Substring(tableStart, tableEnd - tableStart);
        int footnoteWindowEnd = p_webPage.IndexOf(">Trading Hours<", tableEnd, StringComparison.OrdinalIgnoreCase);
        if (footnoteWindowEnd < 0)
            footnoteWindowEnd = Math.Min(p_webPage.Length, tableEnd + 25000);
        Dictionary<int, string> footnotes = ParseNumberedNyseFootnotes(p_webPage.Substring(tableEnd, footnoteWindowEnd - tableEnd));

        List<int> years = new();
        List<Tuple<DateTime, DateTime?>> parsedHolidays = new List<Tuple<DateTime, DateTime?>>();
        foreach (string rowHtml in SplitHtmlElements(tableHtml, "tr", "</tr>"))
        {
            List<string> cells = SplitTableCells(rowHtml);
            if (cells.Count == 0)
                continue;

            if (years.Count == 0)
            {
                for (int i = 0; i < cells.Count; i++)
                {
                    string header = HtmlToPlainText(cells[i]);
                    if (int.TryParse(header, NumberStyles.None, Utils.InvCult, out int year) && year >= 2000 && year <= 2100)
                        years.Add(year);
                }

                continue;
            }

            for (int i = 0; i < years.Count && i + 1 < cells.Count; i++)
                AddHolidayCell(parsedHolidays, cells[i + 1], years[i], footnotes);
        }

        if (years.Count == 0)
            throw new InvalidOperationException("Holiday table year headers were not found.");
        if (parsedHolidays.Count == 0)
            throw new InvalidOperationException("Holiday table rows were found, but no closed days or early closes were parsed.");

        int thisYear = Utils.ConvertTimeFromUtcToEt(DateTime.UtcNow).Year;
        List<Tuple<DateTime, DateTime?>> orderedHolidays = DedupeHolidaysPreferEarlyClose(parsedHolidays, thisYear);
        if (orderedHolidays.Count == 0)
            orderedHolidays = DedupeHolidaysPreferEarlyClose(parsedHolidays, int.MinValue);
        return orderedHolidays;
    }

    private static bool TryFindHolidayTable(string p_webPage, out int p_tableStart, out int p_tableEnd)
    {
        p_tableStart = -1;
        p_tableEnd = -1;
        int searchFrom = 0;
        while (searchFrom < p_webPage.Length)
        {
            int candidate = IndexOfHtmlTag(p_webPage, "table", searchFrom, p_webPage.Length);
            if (candidate < 0)
                return false;
            int candidateEnd = p_webPage.IndexOf("</table>", candidate, StringComparison.OrdinalIgnoreCase);
            if (candidateEnd < 0)
                return false;
            if (TableHasYearHeader(p_webPage, candidate, candidateEnd))
            {
                p_tableStart = candidate;
                p_tableEnd = candidateEnd;
                return true;
            }

            searchFrom = candidateEnd + "</table>".Length;
        }

        return false;
    }

    private static bool TableHasYearHeader(string p_html, int p_start, int p_end)
    {
        int search = p_start;
        while (search < p_end)
        {
            int th = IndexOfHtmlTag(p_html, "th", search, p_end);
            if (th < 0)
                return false;
            int contentStart = p_html.IndexOf('>', th);
            int thEnd = p_html.IndexOf("</th>", th, StringComparison.OrdinalIgnoreCase);
            if (contentStart < 0 || thEnd < 0 || thEnd > p_end || contentStart > thEnd)
                return false;
            string inner = HtmlToPlainText(p_html.Substring(contentStart + 1, thEnd - contentStart - 1));
            if (inner.Length == 4 && inner[0] == '2' && inner[1] == '0' && char.IsDigit(inner[2]) && char.IsDigit(inner[3]))
                return true;
            search = thEnd + "</th>".Length;
        }

        return false;
    }

    private static void AddHolidayCell(List<Tuple<DateTime, DateTime?>> p_holidays, string p_cellHtml, int p_year, Dictionary<int, string> p_footnotes)
    {
        List<Tuple<DateTime, DateTime?>> cellEntries = new List<Tuple<DateTime, DateTime?>>();
        if (TryParseNyseClosedDate(HtmlToPlainText(p_cellHtml), p_year, out DateTime closedDate))
            cellEntries.Add(new Tuple<DateTime, DateTime?>(closedDate, null));

        foreach (int footnoteNumber in ReadSuperscriptNumbers(p_cellHtml))
        {
            if (!p_footnotes.TryGetValue(footnoteNumber, out string? footnote))
                continue;
            ExtractEarlyClosesForYear(footnote, p_year, cellEntries);
        }

        cellEntries.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        p_holidays.AddRange(cellEntries);
    }

    private static List<int> ReadSuperscriptNumbers(string p_html)
    {
        List<int> numbers = new List<int>();
        int search = 0;
        while (search < p_html.Length)
        {
            int sup = IndexOfHtmlTag(p_html, "sup", search, p_html.Length);
            if (sup < 0)
                break;
            int contentStart = p_html.IndexOf('>', sup);
            int supEnd = p_html.IndexOf("</sup>", sup, StringComparison.OrdinalIgnoreCase);
            if (contentStart < 0 || supEnd < 0)
                break;
            string numberText = HtmlToPlainText(p_html.Substring(contentStart + 1, supEnd - contentStart - 1));
            if (int.TryParse(numberText, NumberStyles.None, Utils.InvCult, out int number))
                numbers.Add(number);
            search = supEnd + "</sup>".Length;
        }

        return numbers;
    }

    private static Dictionary<int, string> ParseNumberedNyseFootnotes(string p_htmlAfterTable)
    {
        Dictionary<int, string> footnotes = new Dictionary<int, string>();
        int search = 0;
        while (search < p_htmlAfterTable.Length)
        {
            int sup = IndexOfHtmlTag(p_htmlAfterTable, "sup", search, p_htmlAfterTable.Length);
            if (sup < 0)
                break;
            int contentStart = p_htmlAfterTable.IndexOf('>', sup);
            int supEnd = p_htmlAfterTable.IndexOf("</sup>", sup, StringComparison.OrdinalIgnoreCase);
            if (contentStart < 0 || supEnd < 0)
                break;
            string numberText = HtmlToPlainText(p_htmlAfterTable.Substring(contentStart + 1, supEnd - contentStart - 1));
            search = supEnd + "</sup>".Length;
            if (!int.TryParse(numberText, NumberStyles.None, Utils.InvCult, out int number))
                continue;

            int span = IndexOfHtmlTag(p_htmlAfterTable, "span", search, p_htmlAfterTable.Length);
            if (span < 0 || span > search + 40)
                continue;
            int spanContent = p_htmlAfterTable.IndexOf('>', span);
            int spanEnd = p_htmlAfterTable.IndexOf("</span>", span, StringComparison.OrdinalIgnoreCase);
            if (spanContent < 0 || spanEnd < 0)
                continue;
            string text = HtmlToPlainText(p_htmlAfterTable.Substring(spanContent + 1, spanEnd - spanContent - 1));
            search = spanEnd + "</span>".Length;
            if (text.Length == 0)
                continue;
            bool textIsEarlyClose = text.IndexOf("close early", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!footnotes.TryGetValue(number, out string? existing) || (existing.IndexOf("close early", StringComparison.OrdinalIgnoreCase) < 0 && textIsEarlyClose))
                footnotes[number] = text;
        }

        return footnotes;
    }

    private static void ExtractEarlyClosesForYear(string p_footnote, int p_year, List<Tuple<DateTime, DateTime?>> p_earlyCloses)
    {
        if (!TryReadEarlyCloseTime(p_footnote, out int hour, out int minute))
            return;

        string yearStr = p_year.ToString(Utils.InvCult);
        int search = 0;
        while (search < p_footnote.Length)
        {
            int yearInd = p_footnote.IndexOf(yearStr, search, StringComparison.Ordinal);
            if (yearInd < 0)
                break;
            search = yearInd + yearStr.Length;
            if (!IsIsolatedNumberToken(p_footnote, yearInd, yearStr.Length))
                continue;
            if (!TryReadMonthDayBefore(p_footnote, yearInd, out int month, out int day))
                continue;
            p_earlyCloses.Add(new Tuple<DateTime, DateTime?>(new DateTime(p_year, month, day), new DateTime(p_year, month, day, hour, minute, 0)));
        }
    }

    private static bool TryReadEarlyCloseTime(string p_footnote, out int p_hour, out int p_minute)
    {
        p_hour = 0;
        p_minute = 0;
        const string marker = "close early at ";
        int ind = p_footnote.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (ind < 0)
            return false;
        int start = ind + marker.Length;
        int pm = p_footnote.IndexOf("p.m.", start, StringComparison.OrdinalIgnoreCase);
        int am = p_footnote.IndexOf("a.m.", start, StringComparison.OrdinalIgnoreCase);
        bool isPm;
        int ampmInd;
        if (pm >= 0 && (am < 0 || pm < am))
        {
            isPm = true;
            ampmInd = pm;
        }
        else if (am >= 0)
        {
            isPm = false;
            ampmInd = am;
        }
        else
            return false;

        string timeToken = p_footnote.Substring(start, ampmInd - start).Trim();
        int colon = timeToken.IndexOf(':');
        string hourStr = colon < 0 ? timeToken : timeToken.Substring(0, colon);
        string minuteStr = colon < 0 ? "0" : timeToken.Substring(colon + 1).Trim();
        if (!int.TryParse(hourStr, NumberStyles.None, Utils.InvCult, out p_hour) || !int.TryParse(minuteStr, NumberStyles.None, Utils.InvCult, out p_minute))
            return false;
        if (isPm && p_hour < 12)
            p_hour += 12;
        else if (!isPm && p_hour == 12)
            p_hour = 0;
        return p_hour >= 0 && p_hour <= 23 && p_minute >= 0 && p_minute <= 59;
    }

    private static bool TryReadMonthDayBefore(string p_text, int p_beforeIndex, out int p_month, out int p_day)
    {
        p_month = 0;
        p_day = 0;
        int windowStart = Math.Max(0, p_beforeIndex - 40);
        string window = p_text.Substring(windowStart, p_beforeIndex - windowStart);
        int bestMonthInd = -1;
        int bestMonth = 0;
        for (int i = 0; i < g_monthNames.Length; i++)
        {
            int ind = window.LastIndexOf(g_monthNames[i], StringComparison.OrdinalIgnoreCase);
            if (ind > bestMonthInd)
            {
                bestMonthInd = ind;
                bestMonth = i + 1;
            }
        }

        if (bestMonthInd < 0)
            return false;
        int dayStart = bestMonthInd + g_monthNames[bestMonth - 1].Length;
        while (dayStart < window.Length && !char.IsDigit(window[dayStart]))
            dayStart++;
        int dayEnd = dayStart;
        while (dayEnd < window.Length && char.IsDigit(window[dayEnd]))
            dayEnd++;
        if (dayEnd == dayStart || !int.TryParse(window.Substring(dayStart, dayEnd - dayStart), NumberStyles.None, Utils.InvCult, out p_day))
            return false;
        if (p_day < 1 || p_day > 31)
            return false;
        p_month = bestMonth;
        return true;
    }

    private static bool IsIsolatedNumberToken(string p_text, int p_index, int p_length)
    {
        if (p_index > 0 && char.IsDigit(p_text[p_index - 1]))
            return false;
        int end = p_index + p_length;
        return end >= p_text.Length || !char.IsDigit(p_text[end]);
    }

    private static bool TryParseNyseClosedDate(string p_cellText, int p_year, out DateTime p_date)
    {
        p_date = DateTime.MinValue;
        string text = CollapseWhitespace(p_cellText.Replace('\u00A0', ' '));
        if (text.Length == 0 || IsDashOnly(text))
            return false;

        CultureInfo enUs = CultureInfo.GetCultureInfo("en-US");
        int observed = text.IndexOf("(Observed", StringComparison.OrdinalIgnoreCase);
        if (observed >= 0)
        {
            int start = observed + "(Observed".Length;
            int end = text.IndexOf(')', start);
            if (end < 0 || !DateTime.TryParse(text.Substring(start, end - start) + ", " + p_year.ToString(Utils.InvCult), enUs, DateTimeStyles.AllowWhiteSpaces, out p_date))
                return false;
            p_date = p_date.Date;
            return true;
        }

        int paren = text.IndexOf('(');
        if (paren >= 0)
            text = text.Substring(0, paren).Trim();
        if (!DateTime.TryParse(text + ", " + p_year.ToString(Utils.InvCult), enUs, DateTimeStyles.AllowWhiteSpaces, out p_date))
            return false;
        p_date = p_date.Date;
        return true;
    }

    private static bool IsDashOnly(string p_text)
    {
        bool hasDash = false;
        for (int i = 0; i < p_text.Length; i++)
        {
            char c = p_text[i];
            if (c == '—' || c == '–' || c == '-' || c == '\u2015')
            {
                hasDash = true;
                continue;
            }

            if (!char.IsWhiteSpace(c))
                return false;
        }

        return hasDash;
    }

    private static int IndexOfHtmlTag(string p_html, string p_tagName, int p_start, int p_end)
    {
        string open = "<" + p_tagName;
        int search = p_start;
        while (search < p_end)
        {
            int ind = p_html.IndexOf(open, search, p_end - search, StringComparison.OrdinalIgnoreCase);
            if (ind < 0)
                return -1;
            int after = ind + open.Length;
            if (after >= p_html.Length || p_html[after] == '>' || p_html[after] == '/' || char.IsWhiteSpace(p_html[after]))
                return ind;
            search = after;
        }

        return -1;
    }

    private static List<string> SplitHtmlElements(string p_html, string p_openTag, string p_closeTag)
    {
        List<string> parts = new List<string>();
        int search = 0;
        while (search < p_html.Length)
        {
            int open = IndexOfHtmlTag(p_html, p_openTag, search, p_html.Length);
            if (open < 0)
                break;
            int contentStart = p_html.IndexOf('>', open);
            int close = p_html.IndexOf(p_closeTag, open, StringComparison.OrdinalIgnoreCase);
            if (contentStart < 0 || close < 0 || contentStart > close)
                break;
            parts.Add(p_html.Substring(contentStart + 1, close - contentStart - 1));
            search = close + p_closeTag.Length;
        }

        return parts;
    }

    private static List<string> SplitTableCells(string p_rowHtml)
    {
        List<string> cells = new List<string>();
        int search = 0;
        while (search < p_rowHtml.Length)
        {
            int td = IndexOfHtmlTag(p_rowHtml, "td", search, p_rowHtml.Length);
            int th = IndexOfHtmlTag(p_rowHtml, "th", search, p_rowHtml.Length);
            int open;
            string closeTag;
            if (th >= 0 && (td < 0 || th < td))
            {
                open = th;
                closeTag = "</th>";
            }
            else if (td >= 0)
            {
                open = td;
                closeTag = "</td>";
            }
            else
                break;

            int contentStart = p_rowHtml.IndexOf('>', open);
            int close = p_rowHtml.IndexOf(closeTag, open, StringComparison.OrdinalIgnoreCase);
            if (contentStart < 0 || close < 0 || contentStart > close)
                break;
            cells.Add(p_rowHtml.Substring(contentStart + 1, close - contentStart - 1));
            search = close + closeTag.Length;
        }

        return cells;
    }

    private static string HtmlToPlainText(string p_html)
    {
        string noStyle = RemoveHtmlBlocks(p_html, "style", "</style>");
        string noSup = RemoveHtmlBlocks(noStyle, "sup", "</sup>");
        StringBuilder sb = new StringBuilder(noSup.Length);
        bool inTag = false;
        for (int i = 0; i < noSup.Length; i++)
        {
            char c = noSup[i];
            if (c == '<')
            {
                inTag = true;
                continue;
            }

            if (c == '>')
            {
                inTag = false;
                sb.Append(' ');
                continue;
            }

            if (!inTag)
                sb.Append(c);
        }

        return CollapseWhitespace(WebUtility.HtmlDecode(sb.ToString()).Replace('\u00A0', ' '));
    }

    private static string RemoveHtmlBlocks(string p_html, string p_open, string p_close)
    {
        StringBuilder sb = new StringBuilder(p_html.Length);
        int search = 0;
        while (search < p_html.Length)
        {
            int open = IndexOfHtmlTag(p_html, p_open, search, p_html.Length);
            if (open < 0)
            {
                sb.Append(p_html, search, p_html.Length - search);
                break;
            }

            sb.Append(p_html, search, open - search);
            int close = p_html.IndexOf(p_close, open, StringComparison.OrdinalIgnoreCase);
            if (close < 0)
                break;
            search = close + p_close.Length;
        }

        return sb.ToString();
    }

    private static string CollapseWhitespace(string p_text)
    {
        StringBuilder sb = new StringBuilder(p_text.Length);
        bool pendingSpace = false;
        for (int i = 0; i < p_text.Length; i++)
        {
            if (char.IsWhiteSpace(p_text[i]))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
                sb.Append(' ');
            pendingSpace = false;
            sb.Append(p_text[i]);
        }

        return sb.ToString();
    }

    private static List<Tuple<DateTime, DateTime?>> DedupeHolidaysPreferEarlyClose(List<Tuple<DateTime, DateTime?>> p_holidays, int p_minYear)
    {
        SortedDictionary<DateTime, DateTime?> byDate = new SortedDictionary<DateTime, DateTime?>();
        for (int i = 0; i < p_holidays.Count; i++)
        {
            Tuple<DateTime, DateTime?> holiday = p_holidays[i];
            if (holiday.Item1.Year < p_minYear)
                continue;
            if (!byDate.TryGetValue(holiday.Item1, out DateTime? existingClose) || (existingClose == null && holiday.Item2 != null))
                byDate[holiday.Item1] = holiday.Item2;
        }

        List<Tuple<DateTime, DateTime?>> ordered = new List<Tuple<DateTime, DateTime?>>(byDate.Count);
        foreach (KeyValuePair<DateTime, DateTime?> holiday in byDate)
            ordered.Add(new Tuple<DateTime, DateTime?>(holiday.Key, holiday.Value));
        return ordered;
    }

    // it is important that p_timeUtc can be a Time and it is in UTC. Convert it to ET to work with it.
    public static bool DetermineUsaMarketTradingHours(DateTime p_timeUtc, out bool p_isMarketTradingDay, out DateTime p_openTimeUtc, out DateTime p_closeTimeUtc, TimeSpan p_maxAllowedStaleness)
    {
        p_openTimeUtc = p_closeTimeUtc = DateTime.MinValue;
        p_isMarketTradingDay = false;

        TimeZoneInfo utcZone = TimeZoneInfo.Utc;
        TimeZoneInfo? estZone = null;
        try
        {
            estZone = Utils.FindSystemTimeZoneById(TimeZoneId.EST);
        }
        catch (Exception e)
        {
            Utils.Logger.Error(e, "Exception because of TimeZone conversion ");
            return false;
        }

        DateTime timeET = TimeZoneInfo.ConvertTime(p_timeUtc, utcZone, estZone);

        if (timeET.DayOfWeek == DayOfWeek.Saturday || timeET.DayOfWeek == DayOfWeek.Sunday)
        {
            p_isMarketTradingDay = false;
            return true;
        }

        List<Tuple<DateTime, DateTime?>>? holidaysAndHalfHolidays = GetHolidaysAndHalfHolidaysOrderedWithCloseTimesInET(p_maxAllowedStaleness);
        if (holidaysAndHalfHolidays == null || holidaysAndHalfHolidays.Count == 0)
        {
            Logger.Error("holidaysAndHalfHolidays are not recognized");
            return false; // temporarily off
        }

        DateTime openInET = new(timeET.Year, timeET.Month, timeET.Day, 9, 30, 0);
        DateTime closeInET;
        Tuple<DateTime, DateTime?>? todayHoliday = holidaysAndHalfHolidays.FirstOrDefault(r => r.Item1 == timeET.Date);
        if (todayHoliday == null) // it is a normal day, not holiday: "The NYSE and NYSE MKT are open from Monday through Friday 9:30 a.m. to 4:00 p.m. ET."
        {
            p_isMarketTradingDay = true;
            closeInET = new DateTime(timeET.Year, timeET.Month, timeET.Day, 16, 0, 0);
        }
        else
        { // if it is a holiday or a half-holiday (that there is trading, but early close)
            p_isMarketTradingDay = todayHoliday.Item2 != null; // Item2 is the CloseTime (that is for half-holidays)
            if (todayHoliday.Item2 == null)
            {
                p_isMarketTradingDay = false;
                return true;
            }
            else
            {
                p_isMarketTradingDay = true;
                closeInET = (DateTime)todayHoliday.Item2;  // yes, halfHolidays are in ET
            }
        }

        if (!p_isMarketTradingDay)
            return true;
        p_openTimeUtc = TimeZoneInfo.ConvertTime(openInET, estZone, utcZone);
        p_closeTimeUtc = TimeZoneInfo.ConvertTime(closeInET, estZone, utcZone);
        return true;
    }
}