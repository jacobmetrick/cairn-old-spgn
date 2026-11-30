meta:
  id: spgn
  title: SPGN replay tape container (format 0.x)
  file-extension: spgn
  endian: le
  license: CC0-1.0
doc: |
  Framing of a Slay the Spire 2 .spgn tape. The header and the body records are CBOR
  (RFC 8949); their structure is in spgn.cddl. Non-normative: spec/core.md section 2
  is the source of truth. The CRC-32C (Castagnoli) covers every byte before it; Kaitai
  cannot compute it, so readers check it themselves.
seq:
  - id: magic
    contents: "SPGN"
  - id: format_major
    type: u1
    valid: 0
  - id: format_minor
    type: u1
  - id: header_length
    type: u4
  - id: header_cbor
    size: header_length
    doc: One CBOR map (spgn-header in spgn.cddl).
  - id: body_profile
    type: u1
    valid: 0x56
    doc: "'V' = CBOR body. Spirebird's self-check also accepts 'C' (0x43), never written."
  - id: body_length
    type: u4
  - id: body_cbor
    size: body_length
    doc: |
      A definite-length CBOR array head with N items, then N records, each one CBOR map.
      Records have no length prefix; each is one self-delimiting CBOR item.
  - id: crc32c
    type: u4
    doc: CRC-32C of bytes [0, 15 + header_length + body_length).
