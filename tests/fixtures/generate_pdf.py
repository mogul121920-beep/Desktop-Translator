#!/usr/bin/env python3
"""Regenerate the public PDF fixture. Uses only Python's standard library."""
from pathlib import Path

TITLE = "Synthetic Selection Fixture"
LEFT = [
    "A reference beacon flashes after the test starts.",
    "The monitor detects calibration drift during warmup.",
    "A sample counter clears after each test cycle.",
    "The panel displays a short message when a",
    "simulated frame arrives at the input buffer.",
    "A neutral tone marks the end of the sequence.",
    "No device or recording is used in this fixture.",
]
RIGHT = [
    "The neighboring column holds unrelated test text.",
    "A small indicator changes color at the next step.",
    "The simulated display uses a fixed font size.",
    "This paragraph helps detect selection bleed",
    "when text is close to the next column.",
    "Any readings shown here are fully synthetic.",
]


def pdf_string(value):
    return "(" + value.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)") + ")"


def line(x, y, value, size=11, font="F1"):
    return f"BT /{font} {size} Tf 1 0 0 1 {x} {y} Tm {pdf_string(value)} Tj ET\n"


def make_pdf():
    content = line(47, 742, TITLE, 21, "F2") + line(47, 714, "Public synthetic data for selection and translation tests.", 10)
    content += "0.8 G 306 678 m 306 501 l S 0 G\n"
    content += line(47, 680, "Test sequence", 13, "F2")
    content += line(324, 680, "Adjacent column", 13, "F2")
    for x, rows in [(47, LEFT), (324, RIGHT)]:
        for index, value in enumerate(rows):
            content += line(x, 653 - index * 17, value, 10)
    content += line(47, 476, "Generated locally from invented text. No documents, accounts or logs are included.", 9)
    stream = content.encode("ascii")

    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources "
        b"<< /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>",
        f"<< /Length {len(stream)} >>\nstream\n".encode("ascii") + stream + b"endstream",
        f"<< /Title {pdf_string(TITLE)} /Subject (Public synthetic fixture) >>".encode("ascii"),
    ]
    data = b"%PDF-1.4\n"
    offsets = []
    for index, obj in enumerate(objects, 1):
        offsets.append(len(data))
        data += f"{index} 0 obj\n".encode("ascii") + obj + b"\nendobj\n"
    xref = len(data)
    data += f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode("ascii")
    for offset in offsets:
        data += f"{offset:010d} 00000 n \n".encode("ascii")
    data += (f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R /Info 7 0 R >>\n"
             f"startxref\n{xref}\n%%EOF\n").encode("ascii")
    return data


if __name__ == "__main__":
    Path(__file__).with_name(TITLE + ".pdf").write_bytes(make_pdf())
