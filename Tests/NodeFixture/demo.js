console.log('stdout:', JSON.stringify(process.argv.slice(2)));
console.error('stderr: Node.js fixture is running');
setTimeout(() => {}, 120_000);
