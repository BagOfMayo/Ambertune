"""Makes the small made-up song files that check the phone's audio fingerprints (AudioHash.kt) against the PC's.

Each file has the layout of one container (MP3 with tags of every kind, ADTS AAC, FLAC, WAV, AIFF, M4A, WMA, and odd
cases), with made-up bytes instead of real sound: the fingerprint only cares where the sound bytes are. The PC app's
own results for them are made by tools/desktop-reference (run it after this) into audiohash-expected.json.

Run: python -I tools/make_audiohash_fixtures.py   (writes app/src/test/resources/audiohash/)
"""
import os
import struct
import sys

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "app", "src", "test", "resources", "audiohash")


def noise(n, seed):
    # Repeatable made-up bytes (a simple LCG), never starting a tag by chance.
    out = bytearray()
    x = seed
    for _ in range(n):
        x = (x * 1103515245 + 12345) & 0x7FFFFFFF
        out.append((x >> 16) & 0xFF)
    return bytes(out)


def mpeg(n, seed):
    # MPEG audio frames start with FF Fx.
    return b"\xFF\xFB\x90\x64" + noise(n - 4, seed)


def syncsafe(n):
    return bytes([(n >> 21) & 0x7F, (n >> 14) & 0x7F, (n >> 7) & 0x7F, n & 0x7F])


def id3v2(body_len, footer=False, version=3):
    flags = 0x10 if footer else 0
    body = b"TIT2" + struct.pack(">I", body_len - 10) + b"\x00\x00" + noise(body_len - 10, 7)
    tag = b"ID3" + bytes([version, 0, flags]) + syncsafe(len(body)) + body
    if footer:
        tag += b"3DI" + bytes([version, 0, flags]) + syncsafe(len(body))
    return tag


def id3v1():
    return b"TAG" + b"Title".ljust(30, b"\0") + b"Artist".ljust(30, b"\0") + b"Album".ljust(30, b"\0") + b"1999" + b"\0" * 30 + b"\x0c"


def tag_plus():
    return b"TAG+" + b"\0" * 223


def apev2(header=True):
    items = b"\x05\x00\x00\x00\x00\x00\x00\x00Title\x00Hello"
    size = len(items) + 32  # with the footer, without the header
    flags_footer = 0x80000000 if header else 0
    footer = b"APETAGEX" + struct.pack("<IIII", 2000, size, 1, flags_footer) + b"\0" * 8
    head = b"APETAGEX" + struct.pack("<IIII", 2000, size, 1, 0xA0000000) + b"\0" * 8 if header else b""
    return head + items + footer


def lyrics3v2():
    body = b"LYRICSBEGIN" + b"IND00002" + b"10" + b"LYR00005" + b"Hello"
    return body + str(len(body)).zfill(6).encode() + b"LYRICS200"


def appended_id3v2():
    body = b"TALB" + struct.pack(">I", 6) + b"\x00\x00" + b"\x00Album"
    head = b"ID3\x04\x00\x10" + syncsafe(len(body))
    foot = b"3DI\x04\x00\x10" + syncsafe(len(body))
    return head + body + foot


def chunk_le(cid, body):
    return cid + struct.pack("<I", len(body)) + body + (b"\0" if len(body) & 1 else b"")


def chunk_be(cid, body):
    return cid + struct.pack(">I", len(body)) + body + (b"\0" if len(body) & 1 else b"")


def box(btype, body):
    return struct.pack(">I", len(body) + 8) + btype + body


def flac_block(btype, body, last):
    return bytes([(0x80 if last else 0) | btype]) + struct.pack(">I", len(body))[1:] + body


ASF_HEADER = bytes([0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C])
ASF_DATA = bytes([0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C])
ASF_OTHER = bytes([0x33, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C])


def asf_object(guid, body):
    return guid + struct.pack("<Q", len(body) + 24) + body


def files():
    sound = mpeg(3000, 1)
    yield "mp3-plain.mp3", sound
    yield "mp3-id3v2-id3v1.mp3", id3v2(400) + b"\0" * 256 + sound + id3v1()
    # The same sound with other tags must give the same fingerprint as the one above.
    yield "mp3-other-tags.mp3", id3v2(900, version=4) + sound + id3v1()
    yield "mp3-every-trailing-tag.mp3", id3v2(300, footer=True) + sound + apev2() + lyrics3v2() + tag_plus() + id3v1()
    yield "mp3-ape-without-header.mp3", sound + apev2(header=False)
    yield "mp3-two-id3v2-zeros-between.mp3", b"\0" * 10 + id3v2(200) + b"\0" * 33 + id3v2(150) + b"\0" * 5000 + sound
    yield "mp3-appended-id3v2.mp3", sound + appended_id3v2()
    yield "mp3-trailing-in-other-order.mp3", sound + id3v1() + apev2()
    # A header that only looks like ID3 (version FF): it's sound.
    yield "mp3-false-id3.mp3", b"ID3\xFF\x00\x00" + syncsafe(20) + noise(20, 3) + sound
    # An ID3v2 size that runs past the end: not a tag.
    yield "mp3-id3v2-too-long.mp3", b"ID3\x03\x00\x00" + syncsafe(100000) + sound
    # Tags and nothing else: hashed whole.
    yield "mp3-tags-only.mp3", id3v2(500) + id3v1()
    yield "empty.mp3", b""
    yield "aac-adts.aac", id3v2(120) + b"\xFF\xF1\x50\x80" + noise(2500, 4) + id3v1()

    frames = b"\xFF\xF8\x69\x08" + noise(4000, 5)
    streaminfo = noise(34, 6)
    flac = b"fLaC" + flac_block(0, streaminfo, False) + flac_block(4, b"\x08\0\0\0reference\0\0\0\0", False) + flac_block(1, b"\0" * 500, True) + frames
    yield "flac.flac", flac
    yield "flac-with-id3.flac", id3v2(256) + flac + id3v1()
    yield "flac-other-metadata.flac", b"fLaC" + flac_block(0, streaminfo, False) + flac_block(1, b"\0" * 64, True) + frames
    # A metadata block that runs past the end: not readable as FLAC, hashed whole.
    yield "flac-broken.flac", b"fLaC" + flac_block(0, streaminfo, False) + b"\x81\xFF\xFF\xFF" + noise(100, 9)

    pcm = noise(5001, 10)
    fmt = struct.pack("<HHIIHH", 1, 2, 44100, 176400, 4, 16)
    yield "wav.wav", b"RIFF" + struct.pack("<I", 4 + 8 + 16 + 8 + 9 + 1 + 8 + len(pcm) + 1) + b"WAVE" + chunk_le(b"fmt ", fmt) + chunk_le(b"LIST", b"INFOodd!!") + chunk_le(b"data", pcm)
    # A recording that was never finished: "data" claims more than there is.
    yield "wav-unfinished.wav", b"RIFF\xFF\xFF\xFF\xFFWAVE" + chunk_le(b"fmt ", fmt) + b"data" + struct.pack("<I", 0xFFFFFFF0) + pcm
    yield "wav-without-data.wav", b"RIFF" + struct.pack("<I", 28) + b"WAVE" + chunk_le(b"fmt ", fmt)
    comm = struct.pack(">hIh", 2, 1000, 16) + b"\x40\x0E\xAC\x44" + b"\0" * 6
    ssnd = b"\0" * 8 + noise(4001, 11)
    yield "aiff.aiff", b"FORM" + struct.pack(">I", 4 + 8 + len(comm) + 8 + len(ssnd) + 1) + b"AIFF" + chunk_be(b"COMM", comm) + chunk_be(b"ID3 ", id3v2(64)) + chunk_be(b"SSND", ssnd)
    yield "aifc.aif", b"FORM" + struct.pack(">I", 0) + b"AIFC" + chunk_be(b"FVER", b"\xA2\x80\x51\x40") + chunk_be(b"SSND", ssnd)

    ftyp = box(b"ftyp", b"M4A \0\0\0\0M4A mp42isom")
    moov = box(b"moov", box(b"udta", box(b"meta", noise(300, 12))))
    yield "m4a.m4a", ftyp + moov + box(b"mdat", noise(3000, 13))
    yield "m4a-two-mdat.m4a", ftyp + box(b"mdat", noise(1000, 14)) + box(b"free", b"\0" * 40) + moov + box(b"mdat", noise(1500, 15))
    big_body = noise(2000, 16)
    yield "m4a-64bit-size.m4a", ftyp + struct.pack(">I", 1) + b"mdat" + struct.pack(">Q", len(big_body) + 16) + big_body + moov
    yield "m4a-mdat-to-end.m4a", ftyp + moov + struct.pack(">I", 0) + b"mdat" + noise(2200, 17)
    yield "m4a-without-mdat.m4a", ftyp + moov
    # A box claiming to be smaller than its header: the layout isn't trusted, hashed whole.
    yield "m4a-bad-box.m4a", ftyp + struct.pack(">I", 3) + b"junk" + noise(500, 18)

    header_body = struct.pack("<IBB", 1, 1, 2) + asf_object(ASF_OTHER, noise(200, 19))
    data = noise(3000, 20)
    yield "wma.wma", asf_object(ASF_HEADER, header_body) + asf_object(ASF_DATA, b"\0" * 26 + data) + asf_object(ASF_OTHER, noise(100, 21))
    yield "wma-data-too-long.wma", asf_object(ASF_HEADER, header_body) + ASF_DATA + struct.pack("<Q", 10 ** 9) + data

    yield "unknown.bin", noise(2048, 22)


def main():
    os.makedirs(OUT, exist_ok=True)
    for name, content in files():
        with open(os.path.join(OUT, name), "wb") as f:
            f.write(content)
    print("written to", os.path.normpath(OUT))


if __name__ == "__main__":
    sys.exit(main())
