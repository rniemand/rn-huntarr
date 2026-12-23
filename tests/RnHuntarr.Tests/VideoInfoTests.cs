using RnHuntarr.Transcode;

namespace RnHuntarr.Tests;

/// <summary>LIB-35: ffprobe's streams, read for the encoded copy's row on the movie page.</summary>
public sealed class VideoInfoTests
{
    [Fact]
    public void ParseVideoInfo_takes_the_first_video_and_audio_stream()
    {
        const string json = """
            {"streams":[{"codec_name":"hevc","codec_type":"video","width":1920,"height":800},
              {"codec_name":"aac","codec_type":"audio"},{"codec_name":"ac3","codec_type":"audio"}]}
            """;
        Assert.Equal(("1920x800", "hevc", "aac"), Ffmpeg.ParseVideoInfo(json));
    }

    [Fact]
    public void ParseVideoInfo_without_streams_gives_nulls() =>
        Assert.Equal((null, null, null), Ffmpeg.ParseVideoInfo("""{"streams":[]}"""));

    [Fact]
    public void ParseDetails_lists_every_track_but_not_the_cover() // LIB-79
    {
        const string json = """
            {"streams":[
              {"index":0,"codec_name":"hevc","profile":"Main 10","codec_type":"video","width":3840,"height":1608,"pix_fmt":"yuv420p10le","color_transfer":"smpte2084","avg_frame_rate":"24000/1001",
                "side_data_list":[{"side_data_type":"DOVI configuration record","dv_bl_signal_compatibility_id":1}],"tags":{"BPS-eng":"15000000"}},
              {"index":1,"codec_name":"eac3","codec_type":"audio","sample_rate":"48000","channels":6,"channel_layout":"5.1(side)","bit_rate":"640000","avg_frame_rate":"0/0",
                "disposition":{"default":1},"tags":{"language":"eng","title":"Surround","BPS":"1"}},
              {"index":2,"codec_name":"subrip","codec_type":"subtitle","disposition":{"forced":1},"tags":{"language":"fre"}},
              {"index":3,"codec_name":"mjpeg","codec_type":"video","width":600,"height":900,"disposition":{"attached_pic":1}},
              {"index":4,"codec_name":"ttf","codec_type":"attachment"}],
             "format":{"format_long_name":"Matroska / WebM","duration":"7200.5","bit_rate":"16000000"}}
            """;
        var d = Ffmpeg.ParseDetails(json);
        Assert.Equal(("Matroska / WebM", 7200.5, 16_000_000), (d.Container, d.Duration, d.BitRate));
        Assert.Equal([
            new("video", "hevc", "Main 10", null, null, false, false, false, false, 3840, 1608, 23.976, 10, "Dolby Vision, HDR10", 0, null, 0, 15_000_000),
            new("audio", "eac3", null, "en", "Surround", true, false, false, false, 0, 0, 0, 0, "", 6, "5.1(side)", 48000, 640_000),
            new("subtitle", "subrip", null, "fr", null, false, true, false, false, 0, 0, 0, 0, "", 0, null, 0, 0),
        ], d.Tracks);
    }

    [Theory]
    [InlineData("yuv420p", 8)]
    [InlineData("p010le", 10)]
    [InlineData("yuv422p12be", 12)]
    public void ParseDetails_reads_the_bit_depth_from_the_pixel_format(string format, int depth) =>
        Assert.Equal(depth, Ffmpeg.ParseDetails($$"""{"streams":[{"index":0,"codec_type":"video","pix_fmt":"{{format}}"}]}""").Tracks[0].BitDepth);
}

/// <summary>ENC-13: the encoding ETA.</summary>
public sealed class EncodeEtaTests
{
    [Fact]
    public void Eta_scales_the_time_so_far_by_the_progress_left() =>
        Assert.Equal(90, Encoder.Eta(TimeSpan.FromSeconds(30), 0.0, 0.25)); // 25 % in 30 s: 75 % takes 90 s

    [Fact]
    public void Eta_counts_from_the_first_progress_reported() =>
        Assert.Equal(60, Encoder.Eta(TimeSpan.FromSeconds(20), 0.2, 0.4)); // 20 % in 20 s: 60 % takes 60 s

    [Theory]
    [InlineData(2, 0.0, 0.5)] // too soon
    [InlineData(10, 0.3, 0.305)] // too little progress
    [InlineData(10, 0.0, 1.0)] // done
    public void Eta_is_null_until_it_can_tell(int seconds, double from, double now) =>
        Assert.Null(Encoder.Eta(TimeSpan.FromSeconds(seconds), from, now));
}
