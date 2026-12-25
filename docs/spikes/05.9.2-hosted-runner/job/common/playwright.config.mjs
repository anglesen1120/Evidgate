export default {
  testDir: '.',
  testMatch: 'two.spec.mjs',
  workers: 1,
  outputDir: '/work/results/artifacts',
  reporter: [['line'], ['json', { outputFile: '/work/results/report.json' }]],
  use: {
    baseURL: 'https://allowed.test:8443',
    // The test origin's certificate is self-signed; a real origin's is not.
    ignoreHTTPSErrors: true,
    proxy: { server: 'http://172.16.0.1:3128' },
  },
};
