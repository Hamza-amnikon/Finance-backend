import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path("tmp/pdf-check-deps").resolve()))
from pypdf import PdfReader

output = Path("tmp/document-bank-verification")
receipt_path = Path("tmp/data-reset/branch-bank-clear-receipt-path.txt").read_text().strip()
before = json.loads((Path(receipt_path).parent / "branches-before.json").read_text())
fields = ["BankAccountName", "BankName", "BankAccountNumber", "BankIban", "BankSwiftCode"]
old_values = {str(row.get(field) or "").strip() for row in before for field in fields}
old_values = {value for value in old_values if len(value) >= 4 and value.lower() not in {"test", "none", "n/a"}}
patterns = [r"Bank Details for Wire Transfers", r"Account number\s*:", r"\bIBAN\b", r"BIC Code", r"SWIFT\s*/\s*BIC"]
results = []
for file in sorted(output.glob("*.pdf")):
    reader = PdfReader(file)
    text = "\n".join(page.extract_text() or "" for page in reader.pages)
    if "verification" not in text.lower():
        raise AssertionError(f"Text extraction did not find the sample marker: {file.name}")
    for pattern in patterns:
        if re.search(pattern, text, flags=re.I):
            raise AssertionError(f"Bank detail section remains in {file.name}")
    normalized = re.sub(r"\s+", " ", text).casefold()
    for value in old_values:
        if re.search(r"(?<!\w)" + re.escape(value.casefold()) + r"(?!\w)", normalized):
            raise AssertionError(f"An old bank value remains in {file.name}")
    results.append({"file": file.name, "pages": len(reader.pages), "bankSectionAbsent": True, "oldBankValuesAbsent": True})
    (output / (file.stem + ".txt")).write_text(text, encoding="utf-8")
if len(results) != 12:
    raise AssertionError(f"Expected 12 current-profile PDF samples; found {len(results)}")
(output / "pdf-text-verification.json").write_text(json.dumps({"pdfsChecked": len(results), "results": results}, indent=2))
print(f"PASS: {len(results)} PDF samples have no bank detail sections or prior bank values.")
preview_files = list(output.glob("*-preview.html"))
if len(preview_files) != 14:
    raise AssertionError("Expected 14 rendered previews.")
for file in preview_files + [output / "current-profiles.json"]:
    text = re.sub(r"\s+", " ", file.read_text(encoding="utf-8")).casefold()
    for value in old_values:
        if re.search(r"(?<!\w)" + re.escape(value.casefold()) + r"(?!\w)", text):
            raise AssertionError(f"An old bank value remains in {file.name}")
print("PASS: All 14 previews and current profiles, including default invoice notes, contain no prior bank values.")
