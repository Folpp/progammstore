public final class ProgramHubJavaDemo {
    public static void main(String[] args) throws InterruptedException {
        System.out.println("stdout: " + String.join(" ", args));
        System.err.println("stderr: Java fixture is running");
        Thread.sleep(120_000);
    }
}
