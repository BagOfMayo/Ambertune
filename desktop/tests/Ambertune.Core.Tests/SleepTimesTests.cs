using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

public sealed class SleepTimesTests
{
    [Theory]
    [InlineData("0", "20", 20)]
    [InlineData("1", "30", 90)]
    [InlineData("", "45", 45)]
    [InlineData("2", "", 120)]
    [InlineData(" 3 ", " 5 ", 185)]
    [InlineData("0", "90", 90)] // minutes may go over 59
    [InlineData("23", "59", 1439)]
    public void ParseLength_AcceptsHoursAndMinutes(string hours, string minutes, int expectedMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), SleepTimes.ParseLength(hours, minutes));

    [Theory]
    [InlineData("0", "0")]
    [InlineData("", "")]
    [InlineData("24", "0")] // a day or more
    [InlineData("0", "1440")]
    [InlineData("-1", "30")]
    [InlineData("1.5", "0")]
    [InlineData("a", "10")]
    public void ParseLength_RejectsNothingTooLongAndNonNumbers(string hours, string minutes) =>
        Assert.Null(SleepTimes.ParseLength(hours, minutes));

    [Theory]
    [InlineData("23:30", 23, 30)]
    [InlineData("7:05", 7, 5)]
    [InlineData("07:05", 7, 5)]
    [InlineData("23.30", 23, 30)]
    [InlineData("2330", 23, 30)]
    [InlineData("730", 7, 30)]
    [InlineData("7", 7, 0)]
    [InlineData("0:00", 0, 0)]
    [InlineData("11:30 pm", 23, 30)]
    [InlineData("11:30PM", 23, 30)]
    [InlineData("12 am", 0, 0)]
    [InlineData("12:15 pm", 12, 15)]
    [InlineData("7am", 7, 0)]
    [InlineData("6 p.m.", 18, 0)]
    public void ParseTimeOfDay_AcceptsCommonWaysOfWritingATime(string text, int hour, int minute) =>
        Assert.Equal(new TimeSpan(hour, minute, 0), SleepTimes.ParseTimeOfDay(text));

    [Theory]
    [InlineData("")]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("13 pm")]
    [InlineData("0 am")]
    [InlineData("noon")]
    [InlineData("12:3")]
    [InlineData("123:45")]
    public void ParseTimeOfDay_RejectsWhatIsNotATime(string text) =>
        Assert.Null(SleepTimes.ParseTimeOfDay(text));

    [Fact]
    public void Until_IsLaterToday_OrTomorrowOnceThatTimeHasPassed()
    {
        var now = new DateTime(2026, 11, 23, 22, 40, 30);

        Assert.Equal(new TimeSpan(0, 49, 30), SleepTimes.Until(new TimeSpan(23, 30, 0), now));
        Assert.Equal(new TimeSpan(8, 19, 30), SleepTimes.Until(new TimeSpan(7, 0, 0), now)); // tomorrow morning
        Assert.Equal(new TimeSpan(23, 59, 30), SleepTimes.Until(new TimeSpan(22, 40, 0), now)); // just passed: tomorrow
    }
}
