# The test collection of the Ayrport format

A copy of what the format's own test collection has for readers of `.ayr` files and for services: `files/`, `files.json`,
`names.json` and `lists.json` from commit `07beff3` of the format's repository, which [NOTICE](../../../NOTICE) names, and
`messages.json` from `fc5ee86`. It is under the [Apache License 2.0](LICENSE). `AyrCollectionTests` gives every case to
`backend/Ayrport.Format`, `AyrMessagesTests` asks the API what a work asks in `messages.json`, and both compare the answers.

Never change a file here. When a test looks wrong, the specification decides, and the test is corrected in the format's
repository first.

## Take a newer version

With that repository beside this one:

```sh
rm -r test/fixtures/ayr-format/files
cp -R ../ayr/tests/files ../ayr/tests/{files,names,lists,messages}.json test/fixtures/ayr-format/
cp ../ayr/spec/ayr.schema.json backend/Ayrport.Format/
dotnet test backend/Ayrport.slnx --filter "FullyQualifiedName~Tests.Format|FullyQualifiedName~AyrMessagesTests"
```

`AyrMessagesTests` needs `AYRPORT_TEST_POSTGRES`. Then name the new commit above. When the schema uses a keyword that
`Ayrport.Format` doesn't know, every test fails with its name: add it to `Schema.cs`.

The largest cases aren't in the repository. To test them too, write all cases into an empty folder:

```sh
(cd ../ayr && node tests/make.mjs --all /tmp/ayr-tests)
AYRPORT_TEST_AYR_COLLECTION=/tmp/ayr-tests dotnet test backend/Ayrport.slnx --filter "FullyQualifiedName~AyrCollectionTests"
```
