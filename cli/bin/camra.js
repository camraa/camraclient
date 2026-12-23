#!/usr/bin/env node
'use strict';
const { main } = require('../lib/main');

main(process.argv.slice(2), process).then((code) => { process.exitCode = code; }, (err) => {
    console.error(err);
    process.exitCode = 1;
});
