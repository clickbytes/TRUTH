# P-0010 source record — Mäder et al. primary article access

**Protocol:** [P-0010](../protocols/P-0010.md), frozen at commit `48b0818`. **Retrieved:** 2026-12-10.

## Identity and bibliographic record

The target citation is H. Mäder, A. Guarnieri, J. Doose, N. Nissen, V. N. Markov, A. M. Shtanyuk, A. F. Andrianov, V. N. Shanin and A. F. Krupnov, “Comparative Studies of J′←J = 1←0 CO Line Parameters in Frequency and Time Domains,” *Journal of Molecular Spectroscopy* 180(1), 183–187 (1996), DOI [10.1006/jmsp.1996.0240](https://doi.org/10.1006/jmsp.1996.0240).

The official NIST reference record associated with its neutral ¹²C¹⁶O v=0 J=1←0 line is [reference 96000](https://physics.nist.gov/cgi-bin/MolSpec/references.pl?keyword=96000); NIST displays the citation as *J. Mol. Spectrosc.* 180, 83 (1996). DOI metadata from Crossref confirms title, authors, volume/issue, and pages 183–187. The preserved Crossref JSON is `sources/P-0010-mader-crossref.json`, 4,209 bytes, SHA-256 `877b6cddc18f1e79f89d3166e30b3136d6c9feabc50abe7f9a367ea8cb7686bc`, retrieved from `https://api.crossref.org/works/10.1006/jmsp.1996.0240`. The page-number mismatch is unresolved at NIST’s record level; the DOI metadata consistently identifies the publisher article at pages 183–187. This bibliographic evidence locates the article but cannot establish what its uncertainty means.

P-0002’s existing NIST source record supplies the query, raw response hash, and canonical transcription provenance. No additional NIST line result was acquired or used in this follow-up.

## Primary-content access attempts and limitation

The primary publisher PDF/content was not obtained, so its tables, methods, uncertainty notation and colophon were not inspected:

- DOI landing-page access through the browser tool returned an internal inaccessible-page error.
- The direct Elsevier ScienceDirect PDF URL, using the publisher PII `S0022285296902404` identified by Crossref, returned HTTP 403 (Cloudflare) on 2026-12-10.
- The Elsevier article text endpoint linked by Crossref returned HTTP 429 `RATE_LIMIT_EXCEEDED`; it supplied no article body.
- OpenAlex DOI metadata reports closed access and no repository full-text location. This was used only as an access locator, not as uncertainty evidence.

Search-indexed abstract snippets and third-party bibliographies were not used to answer the uncertainty question. No primary PDF was saved, so no primary-file byte count or SHA-256 exists. The article remains copyrighted (Crossref metadata identifies Academic Press/Elsevier rights); no copy was redistributed.

## Evidence status

Primary uncertainty definition: **not observed**. The access failures do not imply any uncertainty type. In particular, they neither establish nor contradict a one-standard-deviation interpretation of the NIST quoted 0.002 MHz. Protocol outcome is unresolved pending primary full-text access.
