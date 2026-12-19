#include <cuda_runtime.h>
#include <cstdio>
#include <cstdlib>
__global__ void triad(float* a, const float* b, size_t n, int iters, float* out) {
    size_t i = blockIdx.x * (size_t)blockDim.x + threadIdx.x;
    if (i >= n) return;
    float x = a[i];
    for (int k = 0; k < iters; ++k) x = x + 2.5f * b[i];
    a[i] = x;
    if (i == 0) *out = x;
}
int main() {
    size_t n = 1ull << 25; // 8M floats = 32 MiB per array
    size_t bytes = n * sizeof(float);
    float *a, *b, *out; cudaMalloc(&a, bytes); cudaMalloc(&b, bytes); cudaMalloc(&out, sizeof(float));
    cudaMemset(a, 0, bytes); cudaMemset(b, 0x3f, bytes);
    cudaEvent_t s, e; cudaEventCreate(&s); cudaEventCreate(&e);
    int threads = 256; size_t blocks = (n + threads - 1) / threads;
    cudaEventRecord(s);
    for (int r = 0; r < 12000; ++r) triad<<<blocks, threads>>>(a, b, n, 200, out);
    cudaEventRecord(e); cudaEventSynchronize(e);
    float ms = 0; cudaEventElapsedTime(&ms, s, e);
    float h = 0; cudaMemcpy(&h, out, sizeof(float), cudaMemcpyDeviceToHost);
    int dev = 0; cudaDeviceProp prop; cudaGetDeviceProperties(&prop, dev);
    size_t freeb=0, totalb=0; cudaMemGetInfo(&freeb, &totalb);
    printf("device=%s ms=%.1f out=%.1f free_mib=%.0f total_mib=%.0f\n", prop.name, ms, h, freeb/1048576.0, totalb/1048576.0);
    cudaFree(a); cudaFree(b); cudaFree(out);
    return 0;
}
