# Feed fixtures

Drop real feed files here (`.xml` REAXML, `.json`, `.csv`, or a `.zip` with feed files inside).
`GoldenFeedTests` parses every file in this folder (and in `sample-feed/`) and checks that a parser
recognises it and that each listing has an id, suburb, state and postcode (and a street name when the address is shown).

When the real Agentbox template arrives:

1. Copy a representative export here (strip any private owner/vendor details first; do not commit credentials).
2. Run `dotnet test tests\PropertySite.Tests --filter GoldenFeedTests`.
3. If it fails, adjust the parser (`src\PropertySite.Api\Parsing\`), then add specific assertions for the new fields in `ParserTests.cs`.
